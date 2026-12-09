package com.vela.app.ui.components.privacy

import android.app.Activity
import android.app.KeyguardManager
import android.view.WindowManager
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.vela.app.playback.PlaybackMediaSession
import com.vela.app.ui.screens.dashboard.home.CachedData
import com.vela.data.repository.AuthRepository
import com.vela.data.repository.AuthRepositoryProvider
import com.vela.data.repository.MediaRepositoryProvider
import com.vela.shared.R
import java.util.WeakHashMap
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/**
 * 本进程内已通过系统锁屏验证的私密服务器。
 * 只放内存，不落盘；进程退出后自然清空，下次进入应用需要重新验证。
 */
internal object PrivateServerSession {
    /** 已解锁的服务器 id。进程被系统回收或用户划掉应用后失效。 */
    private val unlockedServerIds = MutableStateFlow<Set<String>>(emptySet())
    val unlockedIds: StateFlow<Set<String>> = unlockedServerIds.asStateFlow()

    /**
     * 当前进程里该私密服务器是否已经解锁。
     *
     * @param serverId 已保存服务器 id。
     * @return 本进程内验证成功过则为 true。
     */
    fun isUnlocked(serverId: String): Boolean {
        return serverId.isNotBlank() && serverId in unlockedServerIds.value
    }

    /**
     * 记录本进程内的解锁，直到应用进程结束。
     *
     * @param serverId 刚通过系统锁屏验证的服务器 id。
     */
    fun unlock(serverId: String) {
        if (serverId.isNotBlank()) unlockedServerIds.update { it + serverId }
    }

    /** 是否有已解锁的私密服务器（设置页「立即锁定」是否可用）。 */
    fun hasUnlocked(): Boolean = unlockedServerIds.value.isNotEmpty()

    /**
     * 清除本进程内全部解锁记录（设置页「立即锁定私密服务器」，与 iOS 版一致）。
     * 只影响之后的进入：已经打开的页面不会被立即遮挡，下次进入私密服务器时重新验证。
     */
    fun lockAll() {
        unlockedServerIds.value = emptySet()
    }
}

/** 同一 Activity 内多个私密路由切换过渡时按引用计数维护 FLAG_SECURE，避免退场页面提前清掉防截屏标志。 */
private val secureWindowCounts = WeakHashMap<Activity, Int>()

private fun acquireSecureWindow(activity: Activity) {
    val current = secureWindowCounts[activity] ?: 0
    if (current == 0) {
        activity.window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
    }
    secureWindowCounts[activity] = current + 1
}

private fun releaseSecureWindow(activity: Activity) {
    val next = ((secureWindowCounts[activity] ?: 0) - 1).coerceAtLeast(0)
    if (next == 0) {
        secureWindowCounts.remove(activity)
        activity.window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
    } else {
        secureWindowCounts[activity] = next
    }
}

/** 只接受系统返回的验证成功；取消、未设置锁屏或无法启动验证都保持关闭。 */
@Composable
internal fun rememberDeviceCredentialConfirmation(
    onCancelled: () -> Unit = {},
    onConfirmed: () -> Unit
): () -> Unit {
    val context = LocalContext.current
    val currentOnConfirmed by rememberUpdatedState(onConfirmed)
    val currentOnCancelled by rememberUpdatedState(onCancelled)
    var inFlight by remember { mutableStateOf(false) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        inFlight = false
        if (result.resultCode == Activity.RESULT_OK) {
            currentOnConfirmed()
        } else {
            currentOnCancelled()
        }
    }
    return {
        if (!inFlight) {
            val keyguard = context.getSystemService(KeyguardManager::class.java)
            @Suppress("DEPRECATION")
            val intent = if (keyguard?.isDeviceSecure == true) {
                keyguard.createConfirmDeviceCredentialIntent(
                    context.getString(R.string.server_private_title),
                    context.getString(R.string.server_private_verify)
                )
            } else null
            if (intent == null) {
                Toast.makeText(context, R.string.server_private_no_lock, Toast.LENGTH_LONG).show()
                currentOnCancelled()
            } else {
                try {
                    inFlight = true
                    launcher.launch(intent)
                } catch (_: android.content.ActivityNotFoundException) {
                    inFlight = false
                    Toast.makeText(context, R.string.server_private_unavailable, Toast.LENGTH_LONG).show()
                    currentOnCancelled()
                }
            }
        }
    }
}

/**
 * 用户主动选择私密服务器（进入、切线路、切换账号、打开配置）时的按需解锁守卫：
 * - 非私密服务器或本进程内已解锁：直接执行 [onAllowed]；
 * - 未解锁的私密服务器：先弹系统锁屏/生物识别验证，通过后记录解锁并清理上一会话缓存再继续；
 *   取消则停留在原页，不切换活动会话。
 */
@Composable
internal fun rememberPrivateServerGuard(): (AuthRepository.SavedServer, () -> Unit) -> Unit {
    val context = LocalContext.current
    val mediaRepository = remember(context) { MediaRepositoryProvider.getInstance(context) }
    val scope = rememberCoroutineScope()
    var pendingAction by remember { mutableStateOf<Pair<String, () -> Unit>?>(null) }
    val confirm = rememberDeviceCredentialConfirmation(
        onCancelled = { pendingAction = null }
    ) {
        val pending = pendingAction ?: return@rememberDeviceCredentialConfirmation
        pendingAction = null
        val (serverId, action) = pending
        scope.launch {
            try {
                mediaRepository.clearPersistedHomeSnapshot()
                CachedData.clearAllCache()
                PrivateServerSession.unlock(serverId)
                action()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                Toast.makeText(
                    context,
                    failure.message ?: context.getString(R.string.server_private_unavailable),
                    Toast.LENGTH_SHORT
                ).show()
            }
        }
    }
    return { server, onAllowed ->
        if (!server.isPrivate || PrivateServerSession.isUnlocked(server.id)) {
            onAllowed()
        } else {
            pendingAction = server.id to onAllowed
            confirm()
        }
    }
}

/**
 * 服务器内容路由的私密会话门控：仅在真正进入服务器页面（或进程重建恢复到服务器页面）时生效，
 * 避免冷启动在选服页前就强制解锁，同时保证私密内容不会在未验证前渲染或被截屏。
 */
@Composable
internal fun ServerPrivacyGate(
    activity: Activity?,
    onCancel: () -> Unit = { activity?.finish() },
    content: @Composable () -> Unit
) {
    val context = LocalContext.current
    val repository = remember { AuthRepositoryProvider.getInstance(context) }
    val sessions = remember(repository) { repository.observeActiveSession() }
    val snapshot by sessions.collectAsState(initial = null)
    val active = snapshot?.let { session -> session.savedServers.firstOrNull { it.id == session.activeServerId } }
    var unlocked by remember(active?.id, active?.isPrivate) {
        mutableStateOf(
            active?.let { server -> server.isPrivate && PrivateServerSession.isUnlocked(server.id) } == true
        )
    }
    var unlocking by remember(active?.id) { mutableStateOf(false) }
    var error by remember(active?.id) { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val mediaRepository = remember { MediaRepositoryProvider.getInstance(context) }
    val confirm = rememberDeviceCredentialConfirmation {
        val serverId = active?.id.orEmpty()
        scope.launch {
            unlocking = true
            try {
                mediaRepository.clearPersistedHomeSnapshot()
                CachedData.clearAllCache()
                PrivateServerSession.unlock(serverId)
                unlocked = true
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                error = failure.message ?: context.getString(R.string.server_private_unavailable)
            } finally {
                unlocking = false
            }
        }
    }
    val locked = snapshot != null && active?.isPrivate == true && !unlocked
    // 进程恢复到私密路由或绕过选服入口直接进入时自动弹一次系统验证，取消后可点「解锁」重试或返回选服页。
    var autoPrompted by remember(active?.id) { mutableStateOf(false) }
    LaunchedEffect(active?.id, locked) {
        if (locked && !autoPrompted) {
            autoPrompted = true
            confirm()
        }
    }
    val isPrivate = active?.isPrivate == true
    DisposableEffect(activity, isPrivate) {
        if (isPrivate && activity != null) {
            acquireSecureWindow(activity)
            onDispose { releaseSecureWindow(activity) }
        } else {
            onDispose { }
        }
    }
    if (snapshot == null) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
    } else if (active?.isPrivate == true && !unlocked) {
        BackHandler { onCancel() }
        Column(
            Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(24.dp),
            verticalArrangement = Arrangement.Center,
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(stringResource(R.string.server_private_title), style = MaterialTheme.typography.headlineSmall)
            Spacer(Modifier.height(12.dp))
            Text(stringResource(R.string.server_private_locked))
            Spacer(Modifier.height(20.dp))
            Button(onClick = confirm, enabled = !unlocking) { Text(stringResource(R.string.server_private_unlock)) }
            error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
            snapshot?.savedServers.orEmpty().filterNot { it.isPrivate }.forEach { server ->
                TextButton(enabled = !unlocking, onClick = {
                    scope.launch {
                        unlocking = true
                        try {
                            PlaybackMediaSession.stop(context)
                            mediaRepository.clearPersistedHomeSnapshot()
                            CachedData.clearAllCache()
                            repository.switchServer(server.id).onFailure { error = it.message }
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (failure: Exception) {
                            error = failure.message ?: context.getString(R.string.server_private_unavailable)
                        } finally {
                            unlocking = false
                        }
                    }
                }) { Text(stringResource(R.string.server_private_use_public, server.displayName())) }
            }
            TextButton(onClick = onCancel) { Text(stringResource(R.string.cancel)) }
        }
    } else {
        content()
    }
}
