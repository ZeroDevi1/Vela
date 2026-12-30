package com.vela.data.repository

import android.content.Context
import com.vela.data.network.ServerType

object MediaRepositoryProvider {
    @Volatile
    private var INSTANCE: MediaRepository? = null
    
    fun getInstance(context: Context): MediaRepository {
        return INSTANCE ?: synchronized(this) {
            INSTANCE ?: MediaRepository(context.applicationContext).also { INSTANCE = it }
        }
    }

    internal fun syncSessionStateIfInitialized(
        serverUrl: String?,
        serverType: ServerType?
    ) {
        INSTANCE?.syncSessionState(serverUrl = serverUrl, serverType = serverType)
    }
}
