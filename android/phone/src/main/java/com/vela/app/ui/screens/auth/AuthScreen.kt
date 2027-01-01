package com.vela.app.ui.screens.auth

import com.vela.data.network.ServerType
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuAnchorType
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.TextButton
import com.vela.data.network.ServerCertificateInfo
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.Translate
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.onFocusEvent
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import com.vela.shared.R
import com.vela.app.ui.components.common.amoledAuthFieldColors
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.shared.ui.theme.velaMotion
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings as AndroidSettings
import com.vela.data.repository.AuthRepositoryProvider
import kotlinx.coroutines.launch

enum class AuthStep {
    SERVER_CONNECTION,
    LOGIN
}

@Composable
fun AuthScreen(
    serverUrl: String? = null,
    serverName: String? = null,
    startAtLogin: Boolean = false,
    preferSavedServers: Boolean = false,
    onAddServer: () -> Unit = {},
    onAuthSuccess: () -> Unit
) {
    val context = LocalContext.current
    val authViewModel: AuthScreenViewModel = viewModel {
        AuthScreenViewModel(context.applicationContext as android.app.Application)
    }
    val authRepository = remember { AuthRepositoryProvider.getInstance(context) }
    val serverSwitchViewModel: ServerSwitchViewModel = viewModel {
        ServerSwitchViewModel(context.applicationContext as android.app.Application)
    }
    DisposableEffect(authViewModel) {
        onDispose { authViewModel.cancelPendingConnection() }
    }
    val uiState by authViewModel.uiState.collectAsState()
    val serverSwitchUiState by serverSwitchViewModel.uiState.collectAsState()
    val sessionSnapshot by authRepository.observeActiveSession().collectAsState(
        initial = authRepository.getActiveSessionSnapshot()
    )
    val serverSwitchDialogsState = rememberServerSwitchDialogsState()
    val guardPrivateServer = rememberPrivateServerGuard()

    val login = startAtLogin && !serverUrl.isNullOrBlank()
    val displaySavedServers = preferSavedServers && !login && sessionSnapshot.savedServers.isNotEmpty()
    var currentStep by remember(login) {
        mutableStateOf(if (login) AuthStep.LOGIN else AuthStep.SERVER_CONNECTION)
    }
    var selectedServerName by remember(serverName) { mutableStateOf(serverName) }
    var selectedServerUrl by remember(serverUrl) { mutableStateOf(serverUrl.orEmpty()) }
    val canNavigateBackToServerStep = currentStep == AuthStep.LOGIN && !login


    BackHandler(enabled = canNavigateBackToServerStep && !uiState.isLoginLoading) {
        authViewModel.clearLoginError()
        currentStep = AuthStep.SERVER_CONNECTION
    }

    LaunchedEffect(currentStep, selectedServerUrl) {
        if (currentStep == AuthStep.LOGIN) {
            authViewModel.refreshQuickConnectVisibility(selectedServerUrl)
        }
    }

    val scheme = MaterialTheme.colorScheme
    Surface(
        modifier = Modifier.fillMaxSize(),
        color = scheme.background
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(scheme.background)
                .imePadding()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp, vertical = 16.dp)
        ) {
            ServerSwitchDialogsHost(
                state = serverSwitchDialogsState,
                savedServers = sessionSnapshot.savedServers,
                activeServerId = sessionSnapshot.activeServerId,
                currentServerName = selectedServerName,
                currentServerUrl = selectedServerUrl,
                isSwitching = serverSwitchUiState.isBusy,
                onAddServer = onAddServer,
                onAddUser = { restoredServerUrl, restoredServerName ->
                    selectedServerUrl = restoredServerUrl
                    selectedServerName = restoredServerName
                    currentStep = AuthStep.LOGIN
                },
                onServerSelected = { savedServer, dismissDialog ->
                    guardPrivateServer(savedServer) {
                        serverSwitchViewModel.switchServer(
                            serverId = savedServer.id,
                            activeServerId = sessionSnapshot.activeServerId,
                            onSwitchComplete = {
                                dismissDialog()
                                onAuthSuccess()
                            },
                            onSwitchFailed = { error ->
                                authViewModel.updateServerUrl(savedServer.serverUrl)
                                authViewModel.updateUsername(savedServer.username)
                                authViewModel.updatePassword("")
                                authViewModel.setLoginError(error)
                                selectedServerUrl = savedServer.serverUrl
                                selectedServerName = savedServer.serverName
                                dismissDialog()
                                currentStep = AuthStep.LOGIN
                            }
                        )
                    }
                },
                onRemoveServer = { id, complete ->
                    serverSwitchViewModel.removeServer(id, complete)
                },
                dismissServerDialogOnRequest = false,
                dismissUserDialogOnRequest = true,
                showServerCloseAction = false,
                onServerDialogDismiss = {},
                onUserDialogDismiss = serverSwitchDialogsState::dismissUsers
            )

            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(top = 8.dp)
            ) {
                when {
                    displaySavedServers && currentStep == AuthStep.SERVER_CONNECTION -> {
                        SavedServersGrid(
                            modifier = Modifier.fillMaxSize(),
                            servers = sessionSnapshot.savedServers,
                            activeServerId = sessionSnapshot.activeServerId,
                            isSwitching = serverSwitchUiState.isBusy,
                            onAddServer = onAddServer,
                            onRequestRemoveServer = serverSwitchDialogsState::requestRemoval,
                            onOpenServerUsers = { name, users ->
                                serverSwitchDialogsState.openUsers(name, users)
                            },
                            onServerSelected = { savedServer ->
                                guardPrivateServer(savedServer) {
                                    serverSwitchViewModel.switchServer(
                                        serverId = savedServer.id,
                                        activeServerId = sessionSnapshot.activeServerId,
                                        onSwitchComplete = onAuthSuccess,
                                        onSwitchFailed = { error ->
                                            authViewModel.updateServerUrl(savedServer.serverUrl)
                                            authViewModel.updateUsername(savedServer.username)
                                            authViewModel.updatePassword("")
                                            authViewModel.setLoginError(error)
                                            selectedServerUrl = savedServer.serverUrl
                                            selectedServerName = savedServer.serverName
                                            currentStep = AuthStep.LOGIN
                                        }
                                    )
                                }
                            }
                        )
                    }
                    currentStep == AuthStep.SERVER_CONNECTION -> ServerConnectionContent(
                        modifier = Modifier.fillMaxSize(),
                        serverUrl = uiState.serverUrl,
                        serverType = uiState.serverType,
                        onServerTypeChange = authViewModel::updateServerType,
                        isLoading = uiState.isServerLoading,
                        errorMessage = uiState.serverErrorMessage,
                        onServerUrlChange = authViewModel::updateServerUrl,
                        onConnect = {
                            authViewModel.connectToServer { url, name ->
                                selectedServerUrl = url
                                selectedServerName = name
                                currentStep = AuthStep.LOGIN
                            }
                        }
                    )
                    else -> LoginContent(
                        modifier = Modifier.fillMaxSize(),
                        serverUrl = selectedServerUrl,
                        serverName = selectedServerName,
                        username = uiState.username,
                        password = uiState.password,
                        isLoading = uiState.isLoginLoading,
                        errorMessage = uiState.loginErrorMessage,
                        showQuickConnect = uiState.showQuickConnect,
                        isQuickConnectLoading = uiState.isQuickConnectLoading,
                        quickConnectCode = uiState.quickConnectCode,
                        isPeach = uiState.isPeach,
                        onUsernameChange = authViewModel::updateUsername,
                        onPasswordChange = authViewModel::updatePassword,
                        onLogin = { authViewModel.login(selectedServerUrl, onAuthSuccess) },
                        onQuickConnect = {
                            authViewModel.loginWithQuickConnect(selectedServerUrl, onAuthSuccess)
                        }
                    )
                }
            }


            uiState.pendingCertificate?.let { certificate ->
                ServerCertificateDialog(
                    certificate = certificate,
                    onTrust = {
                        authViewModel.trustPendingCertificate { url, name ->
                            selectedServerUrl = url
                            selectedServerName = name
                            currentStep = AuthStep.LOGIN
                        }
                    },
                    onImportAuthority = {
                        authViewModel.retryAfterAuthorityImport { url, name ->
                            selectedServerUrl = url
                            selectedServerName = name
                            currentStep = AuthStep.LOGIN
                        }
                    },
                    onDismiss = authViewModel::dismissPendingCertificate
                )
            }

            IconButton(
                onClick = {
                    val intent = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        Intent(AndroidSettings.ACTION_APP_LOCALE_SETTINGS).apply {
                            data = Uri.fromParts("package", context.packageName, null)
                        }
                    } else {
                        Intent(AndroidSettings.ACTION_LOCALE_SETTINGS)
                    }
                    runCatching { context.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
                },
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .padding(top = 4.dp, end = 4.dp)
                    .size(48.dp)
            ) {
                Icon(
                    imageVector = Icons.Rounded.Translate,
                    contentDescription = stringResource(R.string.settings_language),
                    tint = scheme.onSurface,
                    modifier = Modifier.size(24.dp)
                )
            }
        }
    }
}

@Composable
private fun AnimatedBrandHero(
    title: String,
    subtitle: String,
    modifier: Modifier = Modifier
) {
    var isPresented by remember { mutableStateOf(false) }
    val motion = MaterialTheme.velaMotion
    val logoAlpha by animateFloatAsState(
        targetValue = if (isPresented) 1f else 0f,
        animationSpec = motion.slowEffectsSpec(),
        label = "brand_logo_alpha"
    )
    val logoScale by animateFloatAsState(
        targetValue = if (isPresented) 1f else 0.92f,
        animationSpec = motion.defaultSpatialSpec(),
        label = "brand_logo_scale"
    )

    LaunchedEffect(Unit) {
        // 品牌动效只在进入页面时播放一次，避免持续漂移分散表单操作注意力。
        isPresented = true
    }

    Column(
        modifier = modifier.fillMaxWidth(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Image(
            painter = painterResource(id = R.drawable.vela_logo),
            contentDescription = stringResource(
                R.string.feature_logo_content_description,
                stringResource(R.string.app_name)
            ),
            modifier = Modifier
                .size(80.dp)
                .graphicsLayer {
                    alpha = logoAlpha
                    scaleX = logoScale
                    scaleY = logoScale
                },
            contentScale = ContentScale.Fit
        )

        Text(
            text = title,
            color = MaterialTheme.colorScheme.onSurface,
            style = MaterialTheme.typography.headlineSmall,
            fontWeight = FontWeight.Bold,
            textAlign = TextAlign.Center
        )

        Text(
            text = subtitle,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(0.88f)
        )
    }
}

@Composable
private fun ServerConnectionContent(
    modifier: Modifier = Modifier,
    serverUrl: String,
    serverType: ServerType,
    onServerTypeChange: (ServerType) -> Unit,
    isLoading: Boolean,
    errorMessage: String?,
    onServerUrlChange: (String) -> Unit,
    onConnect: () -> Unit
) {
    Column(
        modifier = modifier.verticalScroll(rememberScrollState()),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center
    ) {
        AnimatedBrandHero(
            title = stringResource(R.string.settings_add_server_dialog_title),
            subtitle = stringResource(R.string.auth_connect_subtitle),
            modifier = Modifier.padding(bottom = 24.dp)
        )

        ConnectionForm(
            serverUrl = serverUrl,
            serverType = serverType,
            onServerTypeChange = onServerTypeChange,
            isLoading = isLoading,
            errorMessage = errorMessage,
            onServerUrlChange = onServerUrlChange,
            onConnect = onConnect,
            modifier = Modifier.widthIn(max = 480.dp).fillMaxWidth()
        )
    }
}

@Composable
private fun LoginContent(
    modifier: Modifier = Modifier,
    serverUrl: String,
    serverName: String?,
    username: String,
    password: String,
    isLoading: Boolean,
    errorMessage: String?,
    showQuickConnect: Boolean,
    isQuickConnectLoading: Boolean,
    quickConnectCode: String?,
    isPeach: Boolean = false,
    onUsernameChange: (String) -> Unit,
    onPasswordChange: (String) -> Unit,
    onLogin: () -> Unit,
    onQuickConnect: () -> Unit
) {
    Column(
        modifier = modifier.verticalScroll(rememberScrollState()),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center
    ) {
        AnimatedBrandHero(
            title = serverName ?: stringResource(R.string.auth_welcome_back),
            subtitle = if (serverUrl.isNotBlank()) serverUrl else stringResource(R.string.auth_sign_in_subtitle),
            modifier = Modifier.padding(bottom = 20.dp)
        )

        LoginForm(
            username = username,
            password = password,
            isLoading = isLoading,
            errorMessage = errorMessage,
            showQuickConnect = showQuickConnect,
            isQuickConnectLoading = isQuickConnectLoading,
            quickConnectCode = quickConnectCode,
            isPeach = isPeach,
            onUsernameChange = onUsernameChange,
            onPasswordChange = onPasswordChange,
            onLogin = onLogin,
            onQuickConnect = onQuickConnect
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun <T> ServerTypePicker(
    selected: T,
    options: List<T>,
    label: (T) -> String,
    enabled: Boolean,
    onSelected: (T) -> Unit
) {
    var expanded by remember { mutableStateOf(false) }
    ExposedDropdownMenuBox(
        expanded = expanded,
        onExpandedChange = { if (enabled) expanded = it }
    ) {
        OutlinedTextField(
            value = label(selected),
            shape = RoundedCornerShape(14.dp),
            onValueChange = {},
            readOnly = true,
            enabled = enabled,
            modifier = Modifier.fillMaxWidth().menuAnchor(ExposedDropdownMenuAnchorType.PrimaryNotEditable),
            label = { Text(stringResource(R.string.auth_server_type)) },
            trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = expanded) },
            colors = amoledAuthFieldColors()
        )
        ExposedDropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            options.forEach { option ->
                DropdownMenuItem(
                    text = { Text(label(option)) },
                    onClick = { expanded = false; onSelected(option) }
                )
            }
        }
    }
}

@Composable
internal fun ServerAddressField(
    address: String,
    onChange: (String) -> Unit,
    enabled: Boolean,
    modifier: Modifier = Modifier,
    isNavidrome: Boolean = false,
    onGo: (() -> Unit)? = null
) {
    OutlinedTextField(
        value = address,
        onValueChange = onChange,
        label = { Text(stringResource(R.string.server_url)) },
        placeholder = {
            Text(if (isNavidrome) "https://music.example.com" else stringResource(R.string.auth_server_url_placeholder))
        },
        supportingText = if (isNavidrome) null else ({ Text(stringResource(R.string.auth_address_hint)) }),
        modifier = modifier.fillMaxWidth(),
        enabled = enabled,
        singleLine = true,
        keyboardOptions = KeyboardOptions(
            keyboardType = KeyboardType.Uri,
            imeAction = if (onGo == null) ImeAction.Next else ImeAction.Go
        ),
        keyboardActions = KeyboardActions(onGo = { if (address.isNotBlank()) onGo?.invoke() }),
        shape = RoundedCornerShape(14.dp),
        colors = amoledAuthFieldColors()
    )
}

@Composable
private fun ConnectionForm(
    modifier: Modifier = Modifier,
    serverUrl: String,
    serverType: ServerType,
    onServerTypeChange: (ServerType) -> Unit,
    isLoading: Boolean,
    errorMessage: String?,
    onServerUrlChange: (String) -> Unit,
    onConnect: () -> Unit
) {
    val serverUrlBringIntoView = remember { BringIntoViewRequester() }
    val scope = rememberCoroutineScope()
    val motion = MaterialTheme.velaMotion
    Card(
        modifier = modifier,
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
        elevation = CardDefaults.cardElevation(defaultElevation = 2.dp)
    ) {
        Column(
            modifier = Modifier.padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            val automatic = stringResource(R.string.settings_auto)
            ServerTypePicker(
                selected = serverType,
                options = listOf(ServerType.UNKNOWN, ServerType.JELLYFIN, ServerType.EMBY, ServerType.PEACH),
                label = {
                    when (it) {
                        ServerType.UNKNOWN -> automatic
                        ServerType.JELLYFIN -> "Jellyfin"
                        ServerType.EMBY -> "Emby"
                        ServerType.PEACH -> "Peach"
                    }
                },
                enabled = !isLoading,
                onSelected = onServerTypeChange
            )

            ServerAddressField(
                address = serverUrl,
                onChange = onServerUrlChange,
                enabled = !isLoading,
                onGo = onConnect,
                modifier = Modifier
                    .bringIntoViewRequester(serverUrlBringIntoView)
                    .onFocusEvent { state ->
                        if (state.isFocused) {
                            scope.launch { serverUrlBringIntoView.bringIntoView() }
                        }
                    }
            )

            AnimatedVisibility(
                visible = errorMessage != null,
                enter = androidx.compose.animation.fadeIn(motion.defaultEffectsSpec()),
                exit = androidx.compose.animation.fadeOut(motion.fastEffectsSpec())
            ) {
                Text(
                    text = errorMessage ?: "",
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodySmall
                )
            }

            Button(
                onClick = onConnect,
                enabled = !isLoading && serverUrl.isNotBlank(),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(50.dp),
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = MaterialTheme.colorScheme.primary,
                    contentColor = MaterialTheme.colorScheme.onPrimary
                )
            ) {
                if (isLoading) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(20.dp),
                        color = Color.White,
                        strokeWidth = 2.dp
                    )
                } else {
                    Text(stringResource(R.string.auth_connect_to_server))
                }
            }
        }
    }
}

@Composable
private fun LoginForm(
    username: String,
    password: String,
    isLoading: Boolean,
    errorMessage: String?,
    showQuickConnect: Boolean,
    isQuickConnectLoading: Boolean,
    quickConnectCode: String?,
    isPeach: Boolean = false,
    onUsernameChange: (String) -> Unit,
    onPasswordChange: (String) -> Unit,
    onLogin: () -> Unit,
    onQuickConnect: () -> Unit
) {
    // Peach 单用户，没有用户名；口令或访问密码都填在同一个框里，开放访问时可留空。
    val canSubmit = isPeach || username.isNotBlank()
    val usernameBringIntoView = remember { BringIntoViewRequester() }
    val passwordBringIntoView = remember { BringIntoViewRequester() }
    var isPasswordVisible by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val isBusy = isLoading || isQuickConnectLoading
    val motion = MaterialTheme.velaMotion
    Card(
        modifier = Modifier.widthIn(max = 480.dp).fillMaxWidth(),
        shape = RoundedCornerShape(24.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
        elevation = CardDefaults.cardElevation(defaultElevation = 2.dp)
    ) {
        Column(
            modifier = Modifier.padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            if (isPeach) {
                Text(
                    text = stringResource(R.string.auth_peach_secret_hint),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            } else OutlinedTextField(
                value = username,
                onValueChange = onUsernameChange,
                label = { Text(stringResource(R.string.username)) },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.Person,
                        contentDescription = null
                    )
                },
                modifier = Modifier
                    .fillMaxWidth()
                    .bringIntoViewRequester(usernameBringIntoView)
                    .onFocusEvent { state ->
                        if (state.isFocused) {
                            scope.launch { usernameBringIntoView.bringIntoView() }
                        }
                    },
                enabled = !isBusy,
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
                shape = RoundedCornerShape(14.dp),
                colors = amoledAuthFieldColors(hasLeadingIcon = true)
            )

            OutlinedTextField(
                value = password,
                onValueChange = onPasswordChange,
                label = { Text(stringResource(if (isPeach) R.string.auth_peach_secret else R.string.password)) },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.Lock,
                        contentDescription = null
                    )
                },
                visualTransformation = if (isPasswordVisible) {
                    VisualTransformation.None
                } else {
                    PasswordVisualTransformation()
                },
                trailingIcon = {
                    IconButton(onClick = { isPasswordVisible = !isPasswordVisible }) {
                        Icon(
                            imageVector = if (isPasswordVisible) {
                                Icons.Rounded.VisibilityOff
                            } else {
                                Icons.Rounded.Visibility
                            },
                            contentDescription = if (isPasswordVisible) {
                                stringResource(R.string.auth_hide_password)
                            } else {
                                stringResource(R.string.auth_show_password)
                            }
                        )
                    }
                },
                modifier = Modifier
                    .fillMaxWidth()
                    .bringIntoViewRequester(passwordBringIntoView)
                    .onFocusEvent { state ->
                        if (state.isFocused) {
                            scope.launch { passwordBringIntoView.bringIntoView() }
                        }
                    },
                enabled = !isBusy,
                singleLine = true,
                keyboardOptions = KeyboardOptions(
                    keyboardType = KeyboardType.Password,
                    imeAction = ImeAction.Go
                ),
                keyboardActions = KeyboardActions(
                    onGo = { if (!isBusy && canSubmit) onLogin() }
                ),
                shape = RoundedCornerShape(14.dp),
                colors = amoledAuthFieldColors(hasLeadingIcon = true)
            )

            AnimatedVisibility(
                visible = errorMessage != null,
                enter = androidx.compose.animation.fadeIn(motion.defaultEffectsSpec()),
                exit = androidx.compose.animation.fadeOut(motion.fastEffectsSpec())
            ) {
                Text(
                    text = errorMessage ?: "",
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodySmall
                )
            }

            Button(
                onClick = onLogin,
                enabled = !isBusy && canSubmit,
                modifier = Modifier
                    .fillMaxWidth()
                    .height(50.dp),
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = MaterialTheme.colorScheme.primary,
                    contentColor = MaterialTheme.colorScheme.onPrimary
                )
            ) {
                if (isLoading) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(20.dp),
                        color = Color.White,
                        strokeWidth = 2.dp
                    )
                } else {
                    Text(stringResource(R.string.auth_sign_in))
                }
            }

            if (showQuickConnect) {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(
                        onClick = onQuickConnect,
                        enabled = !isBusy,
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(50.dp),
                        shape = RoundedCornerShape(14.dp)
                    ) {
                        if (isQuickConnectLoading && quickConnectCode == null) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(16.dp),
                                strokeWidth = 2.dp,
                                color = Color.White
                            )
                        } else {
                            Text(
                                text = quickConnectCode?.let {
                                    stringResource(R.string.auth_quick_connect_code, it)
                                } ?: if (isQuickConnectLoading) {
                                    stringResource(R.string.auth_generating_code)
                                } else {
                                    stringResource(R.string.auth_quick_connect)
                                },
                                color = Color.White
                            )
                        }
                    }

                    if (quickConnectCode != null) {
                        Text(
                            text = stringResource(R.string.auth_quick_connect_approval_hint),
                            color = Color.White.copy(alpha = 0.75f),
                            style = MaterialTheme.typography.bodySmall,
                            textAlign = TextAlign.Center,
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
            }
        }
    }
}

@Preview(showBackground = true, showSystemUi = true)
@Composable
private fun AuthScreenPreview() {
    AuthScreen(onAuthSuccess = {})
}

@Preview(showBackground = true)
@Composable
private fun ServerConnectionContentPreview() {
    ServerConnectionContent(
        modifier = Modifier,
        serverUrl = "http://192.168.1.100:8096",
        serverType = ServerType.JELLYFIN,
        onServerTypeChange = {},
        isLoading = false,
        errorMessage = null,
        onServerUrlChange = {},
        onConnect = {}
    )
}

@Preview(showBackground = true)
@Composable
private fun LoginContentPreview() {
    LoginContent(
        modifier = Modifier,
        serverUrl = "http://192.168.1.100:8096",
        serverName = "Home Media Server",
        username = "john_doe",
        password = "",
        isLoading = false,
        errorMessage = null,
        showQuickConnect = true,
        isQuickConnectLoading = false,
        quickConnectCode = null,
        onUsernameChange = {},
        onPasswordChange = {},
        onLogin = {},
        onQuickConnect = {}
    )
}

/** 首次连接自签证书的服务器时，展示公钥指纹让用户与服务器上的记录核对后再信任。 */
@Composable
private fun ServerCertificateDialog(
    certificate: ServerCertificateInfo,
    onTrust: () -> Unit,
    onImportAuthority: () -> Unit,
    onDismiss: () -> Unit
) {
    val importAuthority = rememberCertificateAuthorityImport(onImported = { onImportAuthority() })
    AlertDialog(
        onDismissRequest = onDismiss,
        title = {
            Text(
                stringResource(
                    if (certificate.replacesPinned) R.string.auth_certificate_changed_title
                    else R.string.auth_certificate_untrusted_title
                )
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.auth_certificate_message, certificate.hostPort))
                Text(
                    text = stringResource(R.string.auth_certificate_fingerprint),
                    style = MaterialTheme.typography.labelMedium
                )
                Text(
                    text = certificate.fingerprint,
                    style = MaterialTheme.typography.bodySmall.copy(fontFamily = androidx.compose.ui.text.font.FontFamily.Monospace)
                )
                Text(
                    text = stringResource(R.string.auth_certificate_details, certificate.issuer, certificate.notAfter),
                    style = MaterialTheme.typography.bodySmall
                )
                if (certificate.sameIssuerAsPinned) {
                    Text(
                        text = stringResource(R.string.auth_certificate_same_issuer),
                        style = MaterialTheme.typography.bodySmall
                    )
                }
                Text(
                    text = stringResource(R.string.auth_certificate_import_hint),
                    style = MaterialTheme.typography.bodySmall
                )
                TextButton(onClick = importAuthority) {
                    Text(stringResource(R.string.auth_certificate_import_ca))
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onTrust) { Text(stringResource(R.string.auth_certificate_trust)) }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(android.R.string.cancel)) }
        }
    )
}
