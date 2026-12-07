package com.vela.app.ui.components.common

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.vela.app.cast.CastController

@Composable
fun ScreenCastButton(
    onConnectedClick: () -> Unit,
    size: Dp = 34.dp,
    iconSize: Dp = if (size <= 34.dp) 20.dp else 24.dp,
    disconnectedTint: Color = Color.White.copy(alpha = 0.92f),
    connectedTint: Color = Color(0xFF62FFB6)
) {
    val context = LocalContext.current
    val castPlaybackState by CastController.playbackState.collectAsState()
    var showCastDevicePicker by remember { mutableStateOf(false) }

    LaunchedEffect(context) {
        CastController.ensureInitialized(context)
    }

    CastActionButton(
        isConnected = castPlaybackState.isConnected,
        onClick = {
            if (castPlaybackState.isConnected) {
                onConnectedClick()
            } else {
                showCastDevicePicker = true
            }
        },
        size = size,
        iconSize = iconSize,
        disconnectedTint = disconnectedTint,
        connectedTint = connectedTint
    )

    CastDevicePicker(
        isVisible = showCastDevicePicker,
        onDismissRequest = { showCastDevicePicker = false }
    )
}
