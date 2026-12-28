import Foundation
import AVFoundation
import CoreMedia
import UIKit
import VideoToolbox

/// Decodificador e renderizador de hardware zero-copy via AVSampleBufferDisplayLayer (VideoToolbox).
/// Suporta H.264 (AVC) e HEVC (H.265) recebidos em Annex-B pelo protocolo LumaFrame v1.
final class HardwareVideoRenderer {
    let displayLayer = AVSampleBufferDisplayLayer()

    private let lock = NSLock()
    private var formatDesc: CMVideoFormatDescription?
    private var isHevc: Bool = false
    private var spsData: Data?
    private var ppsData: Data?
    private var vpsData: Data?

    init() {
        displayLayer.videoGravity = .resizeAspect
        displayLayer.backgroundColor = UIColor.black.cgColor
    }

    func setFillScreen(_ fill: Bool) {
        DispatchQueue.main.async {
            self.displayLayer.videoGravity = fill ? .resizeAspectFill : .resizeAspect
        }
    }

    func reset(isHevc: Bool) {
        lock.lock()
        self.isHevc = isHevc
        self.formatDesc = nil
        self.spsData = nil
        self.ppsData = nil
        self.vpsData = nil
        lock.unlock()

        DispatchQueue.main.async {
            self.displayLayer.flushAndRemoveImage()
        }
    }

    func submitConfig(_ annexB: Data, isHevc: Bool) {
        let nals = splitAnnexBNals(annexB)
        lock.lock()
        self.isHevc = isHevc
        for nal in nals {
            guard !nal.isEmpty else { continue }
            if isHevc {
                let nalType = (nal[0] >> 1) & 0x3F
                if nalType == 32 { vpsData = nal }
                else if nalType == 33 { spsData = nal }
                else if nalType == 34 { ppsData = nal }
            } else {
                let nalType = nal[0] & 0x1F
                if nalType == 7 { spsData = nal }
                else if nalType == 8 { ppsData = nal }
            }
        }
        rebuildFormatDescriptionLocked()
        lock.unlock()
    }

    func submitFrame(_ annexB: Data, ptsUs: Int64, isKeyframe: Bool, isHevc: Bool) {
        let nals = splitAnnexBNals(annexB)
        guard !nals.isEmpty else { return }

        lock.lock()
        self.isHevc = isHevc
        var avcc = Data(capacity: annexB.count + 16)
        var configUpdated = false

        for nal in nals {
            guard !nal.isEmpty else { continue }
            if isHevc {
                let t = (nal[0] >> 1) & 0x3F
                if t == 32 { vpsData = nal; configUpdated = true; continue }
                if t == 33 { spsData = nal; configUpdated = true; continue }
                if t == 34 { ppsData = nal; configUpdated = true; continue }
            } else {
                let t = nal[0] & 0x1F
                if t == 7 { spsData = nal; configUpdated = true; continue }
                if t == 8 { ppsData = nal; configUpdated = true; continue }
            }

            var lenBE = UInt32(nal.count).bigEndian
            withUnsafeBytes(of: &lenBE) { avcc.append(contentsOf: $0) }
            avcc.append(nal)
        }

        if configUpdated || formatDesc == nil {
            rebuildFormatDescriptionLocked()
        }
        let desc = formatDesc
        lock.unlock()

        guard let fmt = desc, !avcc.isEmpty else { return }
        enqueueSampleBuffer(avcc: avcc, formatDesc: fmt, ptsUs: ptsUs, isKeyframe: isKeyframe)
    }

    private func rebuildFormatDescriptionLocked() {
        if isHevc {
            guard let vps = vpsData, let sps = spsData, let pps = ppsData else { return }
            vps.withUnsafeBytes { vPtr in
                sps.withUnsafeBytes { sPtr in
                    pps.withUnsafeBytes { pPtr in
                        guard let vb = vPtr.baseAddress?.assumingMemoryBound(to: UInt8.self),
                              let sb = sPtr.baseAddress?.assumingMemoryBound(to: UInt8.self),
                              let pb = pPtr.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return }
                        var ptrs: [UnsafePointer<UInt8>] = [vb, sb, pb]
                        var sizes: [Int] = [vps.count, sps.count, pps.count]
                        var outDesc: CMFormatDescription?
                        let status = CMVideoFormatDescriptionCreateFromHEVCParameterSets(
                            allocator: kCFAllocatorDefault,
                            parameterSetCount: 3,
                            parameterSetPointers: &ptrs,
                            parameterSetSizes: &sizes,
                            nalUnitHeaderLength: 4,
                            extensions: nil,
                            formatDescriptionOut: &outDesc
                        )
                        if status == noErr {
                            self.formatDesc = outDesc
                        }
                    }
                }
            }
        } else {
            guard let sps = spsData, let pps = ppsData else { return }
            sps.withUnsafeBytes { sPtr in
                pps.withUnsafeBytes { pPtr in
                    guard let sb = sPtr.baseAddress?.assumingMemoryBound(to: UInt8.self),
                          let pb = pPtr.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return }
                    var ptrs: [UnsafePointer<UInt8>] = [sb, pb]
                    var sizes: [Int] = [sps.count, pps.count]
                    var outDesc: CMFormatDescription?
                    let status = CMVideoFormatDescriptionCreateFromH264ParameterSets(
                        allocator: kCFAllocatorDefault,
                        parameterSetCount: 2,
                        parameterSetPointers: &ptrs,
                        parameterSetSizes: &sizes,
                        nalUnitHeaderLength: 4,
                        formatDescriptionOut: &outDesc
                    )
                    if status == noErr {
                        self.formatDesc = outDesc
                    }
                }
            }
        }
    }

    private func enqueueSampleBuffer(avcc: Data, formatDesc: CMVideoFormatDescription, ptsUs: Int64, isKeyframe: Bool) {
        var blockBuffer: CMBlockBuffer?
        let count = avcc.count
        let createStatus = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: count,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: count,
            flags: 0,
            blockBufferOut: &blockBuffer
        )
        guard createStatus == kCMBlockBufferNoErr, let bb = blockBuffer else { return }

        let replaceStatus = avcc.withUnsafeBytes { ptr -> OSStatus in
            guard let base = ptr.baseAddress else { return -1 }
            return CMBlockBufferReplaceDataBytes(with: base, blockBuffer: bb, offsetIntoDestination: 0, dataLength: count)
        }
        guard replaceStatus == kCMBlockBufferNoErr else { return }

        var sampleBuffer: CMSampleBuffer?
        var timing = CMSampleTimingInfo(
            duration: .invalid,
            presentationTimeStamp: CMTime(value: ptsUs, timescale: 1_000_000),
            decodeTimeStamp: .invalid
        )
        var sampleSize = count
        let sbStatus = CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault,
            dataBuffer: bb,
            formatDescription: formatDesc,
            sampleCount: 1,
            sampleTimingEntryCount: 1,
            sampleTimingArray: &timing,
            sampleSizeEntryCount: 1,
            sampleSizeArray: &sampleSize,
            sampleBufferOut: &sampleBuffer
        )
        guard sbStatus == noErr, let sb = sampleBuffer else { return }

        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sb, createIfNecessary: true) {
            let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(
                dict,
                Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
                Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()
            )
            if !isKeyframe {
                CFDictionarySetValue(
                    dict,
                    Unmanaged.passUnretained(kCMSampleAttachmentKey_NotSync).toOpaque(),
                    Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()
                )
            }
        }

        DispatchQueue.main.async {
            if self.displayLayer.status == .failed {
                self.displayLayer.flush()
            }
            self.displayLayer.enqueue(sb)
        }
    }

    private func splitAnnexBNals(_ data: Data) -> [Data] {
        let bytes = [UInt8](data)
        let n = bytes.count
        var starts: [(pos: Int, scLen: Int)] = []
        var i = 0
        while i + 2 < n {
            if bytes[i] == 0 && bytes[i + 1] == 0 {
                if bytes[i + 2] == 1 {
                    starts.append((i, 3))
                    i += 3
                    continue
                } else if i + 3 < n && bytes[i + 2] == 0 && bytes[i + 3] == 1 {
                    starts.append((i, 4))
                    i += 4
                    continue
                }
            }
            i += 1
        }
        guard !starts.isEmpty else { return [data] }
        var result: [Data] = []
        for idx in 0..<starts.count {
            let start = starts[idx].pos + starts[idx].scLen
            let end = (idx + 1 < starts.count) ? starts[idx + 1].pos : n
            if end > start {
                result.append(Data(bytes[start..<end]))
            }
        }
        return result
    }
}
