package com.vela.app.ui.screens.dashboard.settings

import com.vela.shared.ui.components.common.excludeBottom
import com.vela.shared.ui.components.common.velaPressScale
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.MoreVert
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.ui.text.input.VisualTransformation
import com.vela.app.ui.screens.auth.ServerAddressField
import com.vela.app.ui.screens.auth.ServerTypePicker
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import com.vela.app.ui.components.common.AmoledDialogFrame
import com.vela.app.ui.components.common.amoledAuthFieldColors
import com.vela.app.ui.components.privacy.rememberPrivateServerGuard
import com.vela.app.ui.screens.auth.ProfileImageLoader
import com.vela.app.ui.screens.auth.RemoveServerConfirmDialog
import com.vela.data.repository.AuthRepository
import com.vela.data.network.ServerType
import androidx.compose.material.icons.rounded.Delete
import com.vela.shared.R

private val OnlineDotColor = Color(0xFF4FD06B)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ServersScreen(
    onSignedOut: () -> Unit,
    onServerSwitched: () -> Unit = {},
    onNavigateToNavidrome: (String) -> Unit = {},
    onAddUser: (serverUrl: String, serverName: String?) -> Unit = { _, _ -> },
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val viewModel: ServersViewModel = viewModel {
        ServersViewModel(context.applicationContext as android.app.Application)
    }
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()
    val musicServers by viewModel.musicServers.collectAsStateWithLifecycle()
    val snackbarHostState = remember { SnackbarHostState() }
    var showAddDialog by rememberSaveable { mutableStateOf(false) }
    var pendingRemovalId by remember { mutableStateOf<String?>(null) }
    var configuringServerId by remember { mutableStateOf<String?>(null) }
    val guardPrivateServer = rememberPrivateServerGuard()
    val listState = rememberLazyListState()
    val scrollBehavior = TopAppBarDefaults.pinnedScrollBehavior()
    val fabExpanded by remember { derivedStateOf { listState.firstVisibleItemIndex == 0 } }

    LaunchedEffect(uiState.actionError) {
        val error = uiState.actionError ?: return@LaunchedEffect
        if (configuringServerId != null || pendingRemovalId != null) {
            android.widget.Toast.makeText(context, error, android.widget.Toast.LENGTH_LONG).show()
        } else {
            snackbarHostState.showSnackbar(error)
        }
        viewModel.clearActionError()
    }

    Box(modifier = modifier.fillMaxSize()) {
    Scaffold(
        modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
        containerColor = MaterialTheme.colorScheme.background,
        snackbarHost = { SnackbarHost(snackbarHostState) },
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        stringResource(R.string.settings_server_label),
                        fontWeight = FontWeight.Bold
                    )
                },
                scrollBehavior = scrollBehavior,
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainer
                )
            )
        },
        floatingActionButton = {
            val fabInteraction = remember { MutableInteractionSource() }
            ExtendedFloatingActionButton(
                onClick = { showAddDialog = true },
                expanded = fabExpanded,
                interactionSource = fabInteraction,
                containerColor = MaterialTheme.colorScheme.primaryContainer,
                contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
                icon = {
                    Icon(
                        imageVector = Icons.Rounded.Add,
                        contentDescription = stringResource(R.string.settings_add_server)
                    )
                },
                text = { Text(stringResource(R.string.settings_add_server)) },
                modifier = Modifier.velaPressScale(fabInteraction, pressedScale = 0.94f)
            )
        }
    ) { innerPadding ->
        if (uiState.servers.isEmpty() && musicServers.isEmpty()) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(innerPadding)
                    .padding(horizontal = 24.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = stringResource(R.string.settings_servers_empty),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyLarge
                )
            }
        } else {
            LazyColumn(
                state = listState,
                modifier = Modifier
                    .fillMaxSize()
                    .padding(innerPadding.excludeBottom()),
                // 底部 = 小白条 inset + FAB（56dp）与其外边距，最后一张卡片不会被 FAB 遮住。
                contentPadding = androidx.compose.foundation.layout.PaddingValues(
                    start = 16.dp,
                    end = 16.dp,
                    top = 8.dp,
                    bottom = innerPadding.calculateBottomPadding() + 88.dp
                ),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                items(uiState.servers, key = { it.id }) { server ->
                    ServerAccountRow(
                        server = server,
                        isOnline = server.serverUrl in uiState.reachableUrls,
                        enabled = !uiState.isBusy,
                        onClick = {
                            guardPrivateServer(server) {
                                viewModel.switchServer(server.id, onServerSwitched)
                            }
                        },
                        onConfigure = {
                            guardPrivateServer(server) {
                                configuringServerId = server.id
                            }
                        },
                        onSwitchLine = { lineId ->
                            guardPrivateServer(server) {
                                viewModel.switchServerLine(server.id, lineId, onServerSwitched)
                            }
                        },
                        onAddUser = { onAddUser(server.serverUrl, server.displayName()) },
                        onRemove = {
                            guardPrivateServer(server) { pendingRemovalId = server.id }
                        },
                        modifier = Modifier.animateItem()
                    )
                }
                items(musicServers, key = { it.accountKey }) { server ->
                    val musicInteraction = remember { MutableInteractionSource() }
                    Surface(
                        onClick = { onNavigateToNavidrome(server.accountKey) },
                        enabled = !uiState.isBusy,
                        interactionSource = musicInteraction,
                        shape = MaterialTheme.shapes.large,
                        color = MaterialTheme.colorScheme.surfaceContainerHigh,
                        border = BorderStroke(
                            1.dp,
                            MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.4f)
                        ),
                        modifier = Modifier
                            .animateItem()
                            .velaPressScale(musicInteraction, pressedScale = 0.97f)
                    ) {
                        ListItem(
                            headlineContent = { Text(server.displayName, style = MaterialTheme.typography.titleMedium) },
                            supportingContent = { Text("Navidrome · ${server.username}", maxLines = 1, overflow = TextOverflow.Ellipsis) },
                            leadingContent = {
                                Box(
                                    Modifier
                                        .size(48.dp)
                                        .clip(RoundedCornerShape(16.dp))
                                        .background(MaterialTheme.colorScheme.secondaryContainer),
                                    contentAlignment = Alignment.Center
                                ) {
                                    Icon(Icons.Rounded.MusicNote, null, tint = MaterialTheme.colorScheme.onSecondaryContainer)
                                }
                            },
                            trailingContent = {
                                IconButton(enabled = !uiState.isBusy, onClick = { pendingRemovalId = server.accountKey }) {
                                    Icon(
                                        Icons.Rounded.Delete,
                                        stringResource(R.string.settings_delete_server_named, server.displayName),
                                        tint = MaterialTheme.colorScheme.error
                                    )
                                }
                            },
                            colors = ListItemDefaults.colors(containerColor = Color.Transparent)
                        )
                    }
                }
            }
        }
    }

    if (showAddDialog) {
        AddServerDialog(
            isConnecting = uiState.isConnecting,
            errorMessage = uiState.connectError,
            onEdit = viewModel::clearConnectError,
            onDismiss = {
                if (!uiState.isConnecting) {
                    viewModel.clearConnectError()
                    showAddDialog = false
                }
            },
            onConnect = { serverType, address, username, password, note ->
                viewModel.addServer(
                    address = address,
                    username = username,
                    password = password,
                    note = note,
                    serverType = serverType,
                    onSuccess = {
                        showAddDialog = false
                        onServerSwitched()
                    }
                )
            },
            onConnectNavidrome = { address, username, secret, apiKey, note ->
                viewModel.addNavidrome(address, username, secret, apiKey, note) { accountKey ->
                    showAddDialog = false
                    onNavigateToNavidrome(accountKey)
                }
            }
        )
    }

    val configuringServer = uiState.servers.firstOrNull { it.id == configuringServerId }
    configuringServer?.let { server ->
        ServerConfigScreen(
            server = server,
            isBusy = uiState.isBusy,
            isSaving = uiState.isSavingConfig,
            onRemoveServer = { pendingRemovalId = server.id },
            onDismiss = {
                if (!uiState.isBusy) {
                    configuringServerId = null
                }
            },
            onSave = { note, preferStrmOriginalPath, host, https, port, path, isPrivate ->
                viewModel.saveServerConfig(
                    serverId = server.id,
                    isPrivate = isPrivate,
                    note = note,
                    preferStrmOriginalPath = preferStrmOriginalPath,
                    host = host,
                    https = https,
                    port = port,
                    path = path,
                    onSuccess = { configuringServerId = null }
                )
            },
            onAddLine = { url, name -> viewModel.addServerLine(server.id, url, name) },
            onSwitchLine = { lineId ->
                viewModel.switchServerLine(server.id, lineId, onServerSwitched)
            },
            onRemoveLine = { lineId -> viewModel.removeServerLine(server.id, lineId) },
            onAutoSelect = { viewModel.autoSelectServerLine(server.id) },
            onSetAutoRoute = { enabled -> viewModel.setAutoRouteEnabled(server.id, enabled) }
        )
    }

    ServerRemovalDialog(
        targetId = pendingRemovalId,
        viewModel = viewModel,
        onDismiss = { pendingRemovalId = null },
        onRemoved = { configuringServerId = null },
        onSignedOut = onSignedOut
    )

    if (uiState.isSwitching) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(MaterialTheme.colorScheme.scrim.copy(alpha = 0.48f))
                .clickable(enabled = true, onClick = {}),
            contentAlignment = Alignment.Center
        ) {
            CircularProgressIndicator(
                color = MaterialTheme.colorScheme.primary,
                strokeWidth = 2.dp,
                modifier = Modifier.size(28.dp)
            )
        }
    }
    }
}

/** 按已保存的账号 ID 确认，不使用配置页中尚未保存的地址或备注。 */
@Composable
internal fun ServerRemovalDialog(
    targetId: String?,
    viewModel: ServersViewModel,
    onDismiss: () -> Unit,
    onRemoved: () -> Unit,
    onSignedOut: () -> Unit
) {
    if (targetId == null) return
    val state by viewModel.uiState.collectAsStateWithLifecycle()
    val musicServers by viewModel.musicServers.collectAsStateWithLifecycle()
    val server = state.servers.firstOrNull { it.id == targetId }
    val music = musicServers.firstOrNull { it.accountKey == targetId }
    if (server == null && music == null) {
        // 仅在列表确认条目消失后退出配置，删除失败时保留原表单供重试。
        LaunchedEffect(targetId) {
            onDismiss()
            onRemoved()
        }
        return
    }
    RemoveServerConfirmDialog(
        username = server?.username ?: music?.username.orEmpty(),
        serverName = server?.displayName() ?: music?.displayName.orEmpty(),
        isRemoving = state.isRemoving,
        deletingServer = true,
        onDismiss = { if (!state.isRemoving) onDismiss() },
        onConfirm = {
            if (!state.isBusy) {
                if (server != null) viewModel.removeServer(targetId, onSignedOut)
                else viewModel.removeMusicServer(targetId)
            }
        }
    )
}

@Composable
private fun ServerAccountRow(
    server: AuthRepository.SavedServer,
    isOnline: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
    onConfigure: () -> Unit,
    onSwitchLine: (String) -> Unit,
    onAddUser: () -> Unit,
    onRemove: () -> Unit,
    modifier: Modifier = Modifier
) {
    var menuExpanded by remember { mutableStateOf(false) }
    var lineMenuExpanded by remember { mutableStateOf(false) }
    val lines = server.resolvedLines()
    val interactionSource = remember { MutableInteractionSource() }
    val pulseAlpha by rememberInfiniteTransition(label = "onlinePulse").animateFloat(
        initialValue = 0.55f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 1600),
            repeatMode = RepeatMode.Reverse
        ),
        label = "onlineDotAlpha"
    )

    Surface(
        onClick = onClick,
        enabled = enabled,
        interactionSource = interactionSource,
        shape = MaterialTheme.shapes.large,
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        border = BorderStroke(
            width = 1.dp,
            color = if (isOnline) {
                MaterialTheme.colorScheme.primary.copy(alpha = 0.22f)
            } else {
                MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.4f)
            }
        ),
        modifier = modifier
            .fillMaxWidth()
            .velaPressScale(interactionSource, pressedScale = 0.97f)
    ) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            modifier = Modifier
                .size(48.dp)
                .clip(RoundedCornerShape(16.dp))
                .background(MaterialTheme.colorScheme.surfaceContainerHighest),
            contentAlignment = Alignment.Center
        ) {
            if (server.isPrivate) {
                Icon(Icons.Rounded.Lock, contentDescription = stringResource(R.string.server_private_title),
                    tint = MaterialTheme.colorScheme.primary)
            } else {
                ProfileImageLoader(
                    imageUrl = server.profileImageUrl,
                    serverTypeRaw = server.serverTypeRaw,
                    modifier = Modifier.size(48.dp)
                )
            }
        }
        Spacer(modifier = Modifier.width(12.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = server.displayName().ifBlank { stringResource(R.string.settings_media_server) },
                color = MaterialTheme.colorScheme.onSurface,
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            Spacer(modifier = Modifier.height(4.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .graphicsLayer { alpha = if (isOnline) pulseAlpha else 1f }
                        .clip(CircleShape)
                        .background(
                            if (isOnline) OnlineDotColor
                            else MaterialTheme.colorScheme.outline
                        )
                )
                Spacer(modifier = Modifier.width(6.dp))
                Text(
                    text = server.username,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
        Box {
            IconButton(
                enabled = enabled,
                onClick = { menuExpanded = true }
            ) {
                Icon(
                    imageVector = Icons.Rounded.MoreVert,
                    contentDescription = stringResource(R.string.settings_server_menu),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
            DropdownMenu(
                expanded = menuExpanded,
                onDismissRequest = { menuExpanded = false }
            ) {
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.settings_server_config)) },
                    onClick = {
                        menuExpanded = false
                        onConfigure()
                    }
                )
                if (lines.size > 1) {
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.settings_switch_line)) },
                        onClick = {
                            menuExpanded = false
                            lineMenuExpanded = true
                        }
                    )
                }
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.settings_add_user)) },
                    onClick = {
                        menuExpanded = false
                        onAddUser()
                    }
                )
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.settings_delete_server)) },
                    onClick = {
                        menuExpanded = false
                        onRemove()
                    }
                )
            }
            ServerLineSwitchMenu(
                lines = lines,
                activeLineId = server.activeLine()?.id,
                expanded = lineMenuExpanded,
                onDismiss = { lineMenuExpanded = false },
                onSwitchLine = { lineId ->
                    lineMenuExpanded = false
                    onSwitchLine(lineId)
                }
            )
        }
    }
    }
}

private enum class AddServerType(val label: String, val videoType: ServerType? = null) {
    AUTO(""),
    JELLYFIN("Jellyfin", ServerType.JELLYFIN),
    EMBY("Emby", ServerType.EMBY),
    PEACH("Peach", ServerType.PEACH),
    NAVIDROME("Navidrome")
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AddServerDialog(
    isConnecting: Boolean,
    errorMessage: String?,
    onEdit: () -> Unit,
    onDismiss: () -> Unit,
    onConnect: (
        serverType: ServerType?,
        address: String,
        username: String,
        password: String,
        note: String
    ) -> Unit,
    onConnectNavidrome: (address: String, username: String, secret: String, apiKey: Boolean, note: String) -> Unit
) {
    var type by rememberSaveable { mutableStateOf(AddServerType.AUTO) }
    var note by remember { mutableStateOf("") }
    var address by remember { mutableStateOf("") }
    var username by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var apiKey by remember { mutableStateOf(false) }
    var showPassword by remember(type, apiKey) { mutableStateOf(false) }
    val isNavidrome = type == AddServerType.NAVIDROME
    val needsUsername = type != AddServerType.PEACH && !(isNavidrome && apiKey)
    val automatic = stringResource(R.string.settings_auto)
    val canConnect = !isConnecting && address.isNotBlank() &&
        (!needsUsername || username.isNotBlank()) && (!isNavidrome || password.isNotBlank())

    fun connect() {
        if (!canConnect) return
        if (isNavidrome) onConnectNavidrome(address, username, password, apiKey, note)
        else onConnect(type.videoType, address, username, password, note)
    }

    AmoledDialogFrame(
        dismissOnRequest = !isConnecting,
        onDismiss = onDismiss
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .imePadding()
                .verticalScroll(rememberScrollState())
        ) {
            Text(
                text = stringResource(R.string.settings_add_server_dialog_title),
                style = MaterialTheme.typography.titleLarge,
                color = MaterialTheme.colorScheme.onSurface,
                fontWeight = FontWeight.SemiBold
            )
            Spacer(modifier = Modifier.height(18.dp))
            ServerTypePicker(
                selected = type,
                options = AddServerType.entries,
                label = { it.label.ifBlank { automatic } },
                enabled = !isConnecting,
                onSelected = {
                    if (type != it) {
                        type = it
                        password = ""
                        onEdit()
                    }
                }
            )
            Spacer(modifier = Modifier.height(12.dp))
            ServerAddressField(
                address = address,
                onChange = { address = it; onEdit() },
                enabled = !isConnecting,
                isNavidrome = isNavidrome
            )
            if (isNavidrome) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    listOf(R.string.password, R.string.navidrome_api_key).forEachIndexed { index, label ->
                        val useKey = index == 1
                        SegmentedButton(
                            selected = apiKey == useKey,
                            enabled = !isConnecting,
                            shape = SegmentedButtonDefaults.itemShape(index, 2),
                            onClick = {
                                if (apiKey != useKey) {
                                    apiKey = useKey
                                    password = ""
                                    onEdit()
                                }
                            },
                            label = { Text(stringResource(label)) }
                        )
                    }
                }
            }
            if (isNavidrome) Spacer(modifier = Modifier.height(12.dp))
            if (needsUsername) OutlinedTextField(
                value = username,
                onValueChange = { username = it; onEdit() },
                modifier = Modifier.fillMaxWidth(),
                label = { Text(stringResource(R.string.username)) },
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
                enabled = !isConnecting,
                shape = RoundedCornerShape(14.dp),
                colors = amoledAuthFieldColors()
            )
            Spacer(modifier = Modifier.height(12.dp))
            OutlinedTextField(
                value = password,
                onValueChange = { password = it; onEdit() },
                modifier = Modifier.fillMaxWidth(),
                label = { Text(stringResource(if (isNavidrome && apiKey) R.string.navidrome_api_key else R.string.password)) },
                singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Next),
                enabled = !isConnecting,
                visualTransformation = if (showPassword) VisualTransformation.None else PasswordVisualTransformation(),
                trailingIcon = {
                    IconButton(enabled = !isConnecting, onClick = { showPassword = !showPassword }) {
                        Icon(
                            imageVector = if (showPassword) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                            contentDescription = stringResource(if (showPassword) R.string.auth_hide_password else R.string.auth_show_password)
                        )
                    }
                },
                shape = RoundedCornerShape(14.dp),
                colors = amoledAuthFieldColors()
            )
            Spacer(modifier = Modifier.height(12.dp))
            OutlinedTextField(
                value = note,
                onValueChange = { note = it },
                modifier = Modifier.fillMaxWidth(),
                label = { Text(stringResource(R.string.settings_server_note)) },
                placeholder = { Text(stringResource(R.string.settings_server_note_placeholder)) },
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { connect() }),
                enabled = !isConnecting,
                shape = RoundedCornerShape(14.dp),
                colors = amoledAuthFieldColors()
            )
            if (!errorMessage.isNullOrBlank()) {
                Spacer(modifier = Modifier.height(10.dp))
                Text(
                    text = errorMessage,
                    color = MaterialTheme.colorScheme.error,
                    style = MaterialTheme.typography.bodySmall
                )
            }
            Spacer(modifier = Modifier.height(18.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically
            ) {
                TextButton(
                    enabled = !isConnecting,
                    onClick = onDismiss
                ) {
                    Text(stringResource(R.string.cancel))
                }
                Spacer(modifier = Modifier.width(8.dp))
                Button(
                    onClick = ::connect,
                    enabled = canConnect,
                    colors = ButtonDefaults.buttonColors(
                        containerColor = MaterialTheme.colorScheme.primaryContainer,
                        contentColor = MaterialTheme.colorScheme.onPrimaryContainer
                    )
                ) {
                    if (isConnecting) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(16.dp),
                            strokeWidth = 2.dp,
                            color = MaterialTheme.colorScheme.onPrimaryContainer
                        )
                    } else {
                        Text(stringResource(R.string.settings_server_connect))
                    }
                }
            }
        }
    }
}
