package com.vela.app.ui.screens.auth

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.vela.app.playback.PlaybackMediaSession
import com.vela.app.ui.screens.dashboard.home.CachedData
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

data class ServerSwitchUiState(
    val isSwitching: Boolean = false,
    val isRemoving: Boolean = false
) {
    val isBusy: Boolean get() = isSwitching || isRemoving
}

class ServerSwitchViewModel(application: Application) : AndroidViewModel(application) {
    private val authRepository = AuthRepositoryProvider.getInstance(application)
    private val mediaRepository = MediaRepositoryProvider.getInstance(application)

    private val _uiState = MutableStateFlow(ServerSwitchUiState())
    val uiState: StateFlow<ServerSwitchUiState> = _uiState.asStateFlow()

    fun switchServer(
        serverId: String,
        activeServerId: String?,
        onSwitchComplete: () -> Unit = {},
        onSwitchFailed: (Throwable) -> Unit = {}
    ) {
        if (serverId.isBlank()) return
        if (_uiState.value.isBusy) return
        if (activeServerId == serverId) {
            onSwitchComplete()
            return
        }

        viewModelScope.launch {
            _uiState.value = _uiState.value.copy(
                isSwitching = true
            )

            val switchResult = try {
                authRepository.switchServer(serverId)
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                Result.failure(error)
            }

            switchResult.fold(
                onSuccess = {
                    PlaybackMediaSession.stop(getApplication())
                    mediaRepository.clearPersistedHomeSnapshot()
                    CachedData.clearAllCache()
                    _uiState.value = ServerSwitchUiState()
                    onSwitchComplete()
                },
                onFailure = { error ->
                    _uiState.value = _uiState.value.copy(
                        isSwitching = false
                    )
                    onSwitchFailed(error)
                }
            )
        }
    }

    fun removeServer(
        serverId: String,
        onRemoveComplete: () -> Unit = {},
        onSignedOut: () -> Unit = {}
    ) {
        if (serverId.isBlank()) return
        if (_uiState.value.isBusy) return

        viewModelScope.launch {
            _uiState.value = _uiState.value.copy(
                isRemoving = true
            )

            val removeResult = try {
                authRepository.removeSavedServer(serverId)
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                Result.failure(error)
            }

            removeResult.fold(
                onSuccess = { removal ->
                    if (removal != AuthRepository.ServerRemoval.INACTIVE) {
                        PlaybackMediaSession.stop(getApplication())
                        CachedData.clearAllCache()
                        mediaRepository.clearPersistedHomeSnapshot()
                    }
                    _uiState.value = ServerSwitchUiState()
                    onRemoveComplete()
                    if (removal == AuthRepository.ServerRemoval.SIGNED_OUT) onSignedOut()
                },
                onFailure = { error ->
                    _uiState.value = _uiState.value.copy(
                        isRemoving = false
                    )
                    android.widget.Toast.makeText(
                        getApplication(), error.localizedMessage, android.widget.Toast.LENGTH_LONG
                    ).show()
                }
            )
        }
    }
}
