package com.lumadesk.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Reconstrução de quadros UDP com recuperação XOR FEC (inspirado no RtpVideoQueue do Moonlight).
 *
 * - Suporta perda de até 1 datagrama por bloco de 8 shards sem retransmissão.
 * - Mantém fila curta de no máximo 2 quadros simultâneos para latência constante e sem acúmulo.
 */
class LumaUdpReassembler {
    companion object {
        const val MAGIC: Int = 0x4C55
        const val HEADER_SIZE: Int = 20
        const val DEFAULT_UDP_PORT: Int = 47998
        const val MAX_SHARD_PAYLOAD: Int = 1360
        const val MAX_BLOCK_DATA_SHARDS: Int = 8

        const val FLAG_KEYFRAME: Int = 0x01
        const val FLAG_HEVC: Int = 0x02
        const val FLAG_HAS_FEC: Int = 0x04
    }

    data class AssembledFrame(
        val frameId: Long,
        val data: ByteArray,
        val flags: Int,
        val ptsUs: Long,
        val recoveredByFec: Boolean
    ) {
        val isKeyframe: Boolean get() = (flags and FLAG_KEYFRAME) != 0
        val isHevc: Boolean get() = (flags and FLAG_HEVC) != 0
    }

    private class BlockState(val dataCount: Int) {
        val dataShards = arrayOfNulls<ByteArray>(dataCount)
        var parityShard: ByteArray? = null
        var receivedDataCount = 0
        var recovered = false

        fun isComplete(): Boolean = receivedDataCount == dataCount

        fun tryRecover(): Boolean {
            if (isComplete()) return true
            val parity = parityShard ?: return false
            if (receivedDataCount != dataCount - 1) return false

            var missingIdx = -1
            for (i in 0 until dataCount) {
                if (dataShards[i] == null) {
                    missingIdx = i
                    break
                }
            }
            if (missingIdx < 0) return false

            val out = parity.copyOf()
            for (i in 0 until dataCount) {
                if (i == missingIdx) continue
                val s = dataShards[i] ?: return false
                val limit = minOf(out.size, s.size)
                for (b in 0 until limit) {
                    out[b] = (out[b].toInt() xor s[b].toInt()).toByte()
                }
            }
            dataShards[missingIdx] = out
            receivedDataCount = dataCount
            recovered = true
            return true
        }
    }

    private class FrameSlot(
        val frameId: Long,
        val totalDataShards: Int,
        val flags: Int,
        val ptsUs: Long
    ) {
        val blockCount: Int = (totalDataShards + MAX_BLOCK_DATA_SHARDS - 1) / MAX_BLOCK_DATA_SHARDS
        val blocks: Array<BlockState> = Array(blockCount) { idx ->
            val remain = totalDataShards - idx * MAX_BLOCK_DATA_SHARDS
            BlockState(minOf(MAX_BLOCK_DATA_SHARDS, remain))
        }
        var completedBlocks = 0
        var anyRecovered = false
        var emitted = false
    }

    private val activeSlots = ArrayDeque<FrameSlot>(3)
    private var lastEmittedFrameId: Long = -1L

    var droppedFramesCount: Long = 0L
        private set
    var fecRecoveredFramesCount: Long = 0L
        private set

    fun reset() {
        activeSlots.clear()
        lastEmittedFrameId = -1L
        droppedFramesCount = 0L
        fecRecoveredFramesCount = 0L
    }

    /**
     * Alimenta um datagrama UDP recebido. Retorna um [AssembledFrame] assim que todos os
     * blocos do quadro estiverem completos (diretamente ou via recuperação XOR FEC).
     */
    fun onPacket(packet: ByteArray, length: Int): AssembledFrame? {
        if (length < HEADER_SIZE) return null
        val bb = ByteBuffer.wrap(packet, 0, HEADER_SIZE).order(ByteOrder.BIG_ENDIAN)
        val magic = bb.short.toInt() and 0xFFFF
        if (magic != MAGIC) return null

        val frameId = bb.int.toLong() and 0xFFFFFFFFL
        val blockIndex = bb.short.toInt() and 0xFFFF
        val shardIndexInBlock = bb.get().toInt() and 0xFF
        val dataCountInBlock = bb.get().toInt() and 0xFF
        val totalDataShards = bb.short.toInt() and 0xFFFF
        val flags = bb.get().toInt() and 0xFF
        bb.get() // reserved
        val payloadLen = bb.short.toInt() and 0xFFFF
        val ptsMs = bb.int.toLong() and 0xFFFFFFFFL

        if (totalDataShards <= 0 || dataCountInBlock !in 1..MAX_BLOCK_DATA_SHARDS) return null
        if (HEADER_SIZE + payloadLen > length) return null
        if (frameId <= lastEmittedFrameId) return null

        var slot = activeSlots.firstOrNull { it.frameId == frameId }
        if (slot == null) {
            // Descarta slots antigos se já acumulou 2 quadros (fila curta = latência constante!)
            while (activeSlots.size >= 2) {
                val evicted = activeSlots.removeFirst()
                if (!evicted.emitted) droppedFramesCount++
            }
            slot = FrameSlot(frameId, totalDataShards, flags, ptsMs * 1_000L)
            activeSlots.addLast(slot)
        }

        if (slot.emitted || blockIndex >= slot.blocks.size) return null
        val block = slot.blocks[blockIndex]
        if (block.dataCount != dataCountInBlock) return null

        val wasComplete = block.isComplete()
        if (shardIndexInBlock < dataCountInBlock) {
            if (block.dataShards[shardIndexInBlock] == null) {
                block.dataShards[shardIndexInBlock] = packet.copyOfRange(HEADER_SIZE, HEADER_SIZE + payloadLen)
                block.receivedDataCount++
            }
        } else if (shardIndexInBlock == dataCountInBlock) {
            if (block.parityShard == null) {
                block.parityShard = packet.copyOfRange(HEADER_SIZE, HEADER_SIZE + payloadLen)
            }
        } else {
            return null
        }

        if (!wasComplete) {
            if (block.isComplete() || block.tryRecover()) {
                slot.completedBlocks++
                if (block.recovered) slot.anyRecovered = true
            }
        }

        if (slot.completedBlocks == slot.blockCount) {
            slot.emitted = true
            // Remove este slot e quaisquer mais antigos incompletos
            while (activeSlots.isNotEmpty()) {
                val head = activeSlots.removeFirst()
                if (head.frameId < slot.frameId && !head.emitted) {
                    droppedFramesCount++
                }
                if (head.frameId == slot.frameId) break
            }
            lastEmittedFrameId = slot.frameId
            if (slot.anyRecovered) fecRecoveredFramesCount++

            var totalBytes = 0
            for (b in slot.blocks) {
                for (s in b.dataShards) totalBytes += (s?.size ?: 0)
            }
            val merged = ByteArray(totalBytes)
            var pos = 0
            for (b in slot.blocks) {
                for (s in b.dataShards) {
                    if (s != null) {
                        System.arraycopy(s, 0, merged, pos, s.size)
                        pos += s.size
                    }
                }
            }
            return AssembledFrame(
                frameId = slot.frameId,
                data = merged,
                flags = slot.flags,
                ptsUs = slot.ptsUs,
                recoveredByFec = slot.anyRecovered
            )
        }

        return null
    }
}
