package com.wink.sink.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.wink.sink.shizuku.ReceiverState

@Composable
fun HomeScreen(
    receiverState: ReceiverState,
    shizukuReady: Boolean,
    shizukuPermissionGranted: Boolean,
    audioEnabled: Boolean,
    onToggleAudio: (Boolean) -> Unit,
    onRequestShizuku: () -> Unit,
    onActivateReceiver: () -> Unit,
    onStopReceiver: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color(0xFF0E1116))
            .padding(32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center
    ) {
        Text(
            text = "Win+K Sink",
            color = Color.White,
            fontSize = 34.sp,
            fontWeight = FontWeight.Bold
        )
        Spacer(modifier = Modifier.height(6.dp))
        Text(
            text = "Lenovo Idea Tab Pro Gen 2 • Receptor Miracast de Ultra-Baixa Latência",
            color = Color(0xFF9AA4B2),
            fontSize = 14.sp
        )

        Spacer(modifier = Modifier.height(28.dp))

        Card(
            modifier = Modifier.widthIn(max = 520.dp).fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF171C24))
        ) {
            Column(modifier = Modifier.padding(20.dp)) {
                StatusRow(
                    label = "Shizuku (sem root)",
                    value = when {
                        shizukuPermissionGranted -> "Conectado e autorizado"
                        shizukuReady -> "Rodando (falta permissão)"
                        else -> "Inicie o app Shizuku"
                    },
                    ok = shizukuPermissionGranted
                )
                Spacer(modifier = Modifier.height(10.dp))
                StatusRow(
                    label = "Estado do receptor",
                    value = when (receiverState) {
                        ReceiverState.Idle -> "Parado"
                        is ReceiverState.WaitingForWindows ->
                            "Aguardando Win+K (${receiverState.deviceName})"
                        is ReceiverState.Connected -> "Conectado a ${receiverState.sourceHost}"
                        is ReceiverState.Error -> "Erro: ${receiverState.message}"
                    },
                    ok = receiverState is ReceiverState.WaitingForWindows ||
                        receiverState is ReceiverState.Connected
                )
                Spacer(modifier = Modifier.height(14.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column {
                        Text("Áudio via Miracast", color = Color.White, fontSize = 14.sp)
                        Text(
                            "Desligado por padrão (zero buffer extra)",
                            color = Color(0xFF8B949E),
                            fontSize = 12.sp
                        )
                    }
                    Switch(checked = audioEnabled, onCheckedChange = onToggleAudio)
                }
            }
        }

        Spacer(modifier = Modifier.height(24.dp))

        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            if (!shizukuPermissionGranted) {
                OutlinedButton(onClick = onRequestShizuku) {
                    Text("Autorizar Shizuku")
                }
            }

            if (receiverState is ReceiverState.Idle || receiverState is ReceiverState.Error) {
                Button(
                    onClick = onActivateReceiver,
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2F81F7))
                ) {
                    Text(
                        text = "Ativar receptor Win+K",
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp),
                        style = MaterialTheme.typography.titleMedium
                    )
                }
            } else {
                Button(
                    onClick = onStopReceiver,
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFD93F3C))
                ) {
                    Text("Desativar receptor")
                }
            }
        }

        if (receiverState is ReceiverState.WaitingForWindows) {
            Spacer(modifier = Modifier.height(16.dp))
            Text(
                text = "No Windows, pressione Win + K e selecione \"${receiverState.deviceName}\"",
                color = Color(0xFF58A6FF),
                fontSize = 14.sp
            )
            Spacer(modifier = Modifier.height(10.dp))
            Card(
                modifier = Modifier.widthIn(max = 640.dp).fillMaxWidth(),
                shape = RoundedCornerShape(10.dp),
                colors = CardDefaults.cardColors(containerColor = Color(0xFF0A0D12))
            ) {
                Text(
                    text = receiverState.diagnostic,
                    color = Color(0xFF8B949E),
                    fontSize = 11.sp,
                    lineHeight = 16.sp,
                    modifier = Modifier.padding(12.dp)
                )
            }
        }
    }
}

@Composable
private fun StatusRow(label: String, value: String, ok: Boolean) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(text = label, color = Color(0xFF9AA4B2), fontSize = 13.sp)
        Text(
            text = value,
            color = if (ok) Color(0xFF3FB950) else Color(0xFFE3B341),
            fontSize = 13.sp,
            fontWeight = FontWeight.Medium
        )
    }
}
