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
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
fun HomeScreen(
    tabletIp: String,
    port: Int,
    isListening: Boolean,
    statusMessage: String,
    onStartListening: () -> Unit,
    onStopListening: () -> Unit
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
            text = "Win+K Sink • Monitor Colorido",
            color = Color.White,
            fontSize = 32.sp,
            fontWeight = FontWeight.Bold
        )
        Spacer(modifier = Modifier.height(6.dp))
        Text(
            text = "Lenovo Idea Tab Pro Gen 2 • Receptor H.264 Ultra-Baixa Latência (Zero ADM no Windows)",
            color = Color(0xFF9AA4B2),
            fontSize = 14.sp
        )

        Spacer(modifier = Modifier.height(26.dp))

        Card(
            modifier = Modifier.widthIn(max = 540.dp).fillMaxWidth(),
            shape = RoundedCornerShape(16.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF171C24))
        ) {
            Column(
                modifier = Modifier.padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text(
                    text = "IP deste tablet (digite no WinKSinkSender.exe)",
                    color = Color(0xFF9AA4B2),
                    fontSize = 13.sp
                )
                Spacer(modifier = Modifier.height(8.dp))
                Text(
                    text = "$tabletIp:$port",
                    color = Color(0xFF58A6FF),
                    fontSize = 30.sp,
                    fontWeight = FontWeight.Bold,
                    fontFamily = FontFamily.Monospace
                )
                Spacer(modifier = Modifier.height(14.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(text = "Status", color = Color(0xFF9AA4B2), fontSize = 13.sp)
                    Text(
                        text = statusMessage,
                        color = if (isListening) Color(0xFF3FB950) else Color(0xFFE3B341),
                        fontSize = 13.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(24.dp))

        if (!isListening) {
            Button(
                onClick = onStartListening,
                colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2F81F7))
            ) {
                Text(
                    text = "Ativar monitor",
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 6.dp),
                    style = MaterialTheme.typography.titleMedium
                )
            }
        } else {
            Button(
                onClick = onStopListening,
                colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFD93F3C))
            ) {
                Text(
                    text = "Parar monitor",
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 6.dp),
                    style = MaterialTheme.typography.titleMedium
                )
            }
        }

        Spacer(modifier = Modifier.height(18.dp))
        Text(
            text = "Dica USB-C sem adb: ative \"Ancoragem USB\" nas configurações do tablet e use o novo IP mostrado aqui!",
            color = Color(0xFF6E7681),
            fontSize = 12.sp
        )
    }
}
