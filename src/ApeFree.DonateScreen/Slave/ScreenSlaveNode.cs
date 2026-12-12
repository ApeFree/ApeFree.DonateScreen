using ApeFree.ApeRpc;
using ApeFree.ApeRpc.BytesIO;
using ApeFree.DonateScreen.Contracts;
using ApeFree.DonateScreen.Master;
using ApeFree.MixP2P.BytesIO;
using ApeFree.MixP2P.Core;
using STTech.BytesIO.Core;
using STTech.BytesIO.Tcp;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeFree.DonateScreen.Slave
{
    /// <summary>
    /// Slave 受控端节点管理器。
    /// 负责基于 MixP2P 监听自身设备号的 MQTT 信令等待 Master 接入、开放本地 TCP 端口监听等待 Master 接入，
    /// 或主动向 Master 发起 TCP 直连（反向穿透），挂载 ApeRpc 插件、发布屏幕与键鼠服务。
    /// </summary>
    public class ScreenSlaveNode : IDisposable
    {
        private readonly ScreenSlaveOptions _options;
        private readonly object _lock = new();
        private readonly ConcurrentDictionary<BytesClient, bool> _connectedMasters = new();
        private RpcTerminal? _terminal;
        private BytesClient? _client;
        private TcpServer? _tcpServer;
        private MixP2PNode? _mixP2PNode;
        private BytesRpcTerminalAddon? _addon;
        private ScreenShareService? _screenService;
        private InputControlService? _inputService;
        private CancellationTokenSource? _reconnectCts;
        private bool _isDisposed;

        /// <summary>
        /// 连接状态发生变化事件
        /// </summary>
        public event EventHandler<bool>? ConnectionStatusChanged;

        /// <summary>
        /// 当有 Master 客户端接入时触发 (TCP Listen / MixP2P 模式)
        /// </summary>
        public event EventHandler<BytesClient>? MasterConnected;

        /// <summary>
        /// 当 Master 客户端断开连接时触发 (TCP Listen / MixP2P 模式)
        /// </summary>
        public event EventHandler<BytesClient>? MasterDisconnected;

        /// <summary>
        /// 是否处于已连接状态（Connect 模式下已连上 Master，或 Listen/MixP2P 模式下有至少一个 Master 接入）
        /// </summary>
        public bool IsConnected => (_client != null && _client.IsConnected) || !_connectedMasters.IsEmpty;

        /// <summary>
        /// 本地服务端或 MixP2P 设备号监听是否正在运行 (Listen / MixP2P 模式)
        /// </summary>
        public bool IsListening => (_tcpServer != null && _tcpServer.IsListening) || (_mixP2PNode != null && _mixP2PNode.IsRunning);

        /// <summary>
        /// MixP2P 设备号监听是否就绪
        /// </summary>
        public bool IsP2PListening => _mixP2PNode != null && _mixP2PNode.IsRunning;

        /// <summary>
        /// 当前已连入的 Master 客户端数量
        /// </summary>
        public int ConnectedMasterCount => _connectedMasters.Count;

        /// <summary>
        /// MixP2P 模式下本机监听的设备号（不含产品前缀）
        /// </summary>
        public string? LocalDeviceId { get; private set; }

        /// <summary>
        /// MixP2P 模式下实际生效的配对接入密码（空字符串表示无密模式）
        /// </summary>
        public string? EffectiveAccessCode { get; private set; }

        /// <summary>
        /// 屏幕共享核心服务
        /// </summary>
        public ScreenShareService? ScreenService => _screenService;

        /// <summary>
        /// 键盘鼠标控制服务（在仅观看模式下为 null）
        /// </summary>
        public InputControlService? InputService => _inputService;

        /// <summary>
        /// 节点配置
        /// </summary>
        public ScreenSlaveOptions Options => _options;

        public ScreenSlaveNode(ScreenSlaveOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>
        /// 启动 Slave 节点（按配置选择 MixP2P 设备号监听、TCP 监听端口或主动 TCP 连接 Master）
        /// </summary>
        public async Task<bool> StartAsync()
        {
            lock (_lock)
            {
                if (IsConnected || IsListening) return true;
                _reconnectCts?.Cancel();
                _reconnectCts = new CancellationTokenSource();
            }

            if (_options.UseP2P)
            {
                return await StartMixP2PListeningAsync().ConfigureAwait(false);
            }
            else if (_options.TransportMode == NetworkTransportMode.Listen)
            {
                return await StartListeningAsync().ConfigureAwait(false);
            }
            else
            {
                return await ConnectInternalAsync().ConfigureAwait(false);
            }
        }

        private void RegisterLocalServices(string nodeName)
        {
            _screenService = new ScreenShareService(_options.CaptureOptions, null, _options.ShareMode, nodeName);
            _terminal!.RegisterService(_screenService);

            if (_options.ShareMode == ScreenShareMode.FullControl)
            {
                _inputService = new InputControlService();
                _terminal.RegisterService(_inputService);
            }
            else
            {
                _inputService = null;
            }
        }

        #region MixP2P 设备号监听模式

        private async Task<bool> StartMixP2PListeningAsync()
        {
            try
            {
                string nodeName = string.IsNullOrWhiteSpace(_options.NodeName)
                    ? $"Slave-{Environment.MachineName}"
                    : _options.NodeName;

                string rawDeviceId;
                string? effectiveCode = _options.AccessCode;

                if (string.IsNullOrWhiteSpace(_options.DeviceId))
                {
                    var identity = DeviceIdentityHelper.LoadOrCreate("DonateScreen", _options.IdentityStoragePath);
                    rawDeviceId = identity.DeviceId;
                    effectiveCode ??= identity.AccessCode;
                }
                else
                {
                    rawDeviceId = DeviceIdentityHelper.StripProductPrefix(
                        DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                        _options.DeviceId.Trim());
                }

                LocalDeviceId = rawDeviceId;
                EffectiveAccessCode = effectiveCode ?? string.Empty;

                var scopedTerminalId = DeviceIdentityHelper.FormatScopedTerminalId(
                    DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                    rawDeviceId);

                var mixOptions = MixP2PByteRpcDefaults.CreateOptions(
                    mqttHost: _options.MqttHost,
                    mqttPort: _options.MqttPort,
                    useTls: _options.MqttUseTls,
                    mqttUsername: _options.MqttUsername,
                    mqttPassword: _options.MqttPassword,
                    accessCode: EffectiveAccessCode,
                    dangerousAcceptAnyServerCertificate: _options.MqttDangerousAcceptAnyServerCertificate,
                    stunServers: _options.StunServers,
                    turnServers: _options.TurnServers);

                _terminal = new RpcTerminal(new TerminalInfo { Name = nodeName });
                _addon = new BytesRpcTerminalAddon(_terminal);
                RegisterLocalServices(nodeName);

                var mixNode = new MixP2PNode(scopedTerminalId, mixOptions);
                mixNode.ClientConnected += (s, p2pClient) =>
                {
                    var adapter = new MixP2PBytesClient(
                        p2pClient,
                        client =>
                        {
                            client.OnDisconnected += (_, __) =>
                            {
                                _connectedMasters.TryRemove(client, out bool _);
                                _addon?.UnbindClient(client);
                                MasterDisconnected?.Invoke(this, client);
                                if (_connectedMasters.IsEmpty)
                                {
                                    _inputService?.ResetInputState();
                                    ConnectionStatusChanged?.Invoke(this, false);
                                }
                                client.Dispose();
                            };
                            _addon.BindClient(client);
                            _connectedMasters.TryAdd(client, true);
                        },
                        disconnectOnReconnecting: true,
                        ownsP2PClient: true);

                    MasterConnected?.Invoke(this, adapter);
                    ConnectionStatusChanged?.Invoke(this, true);
                    NotifyMasterOnlineWithRetry(adapter);
                };

                _mixP2PNode = mixNode;
                await mixNode.StartAsync().ConfigureAwait(false);
                _screenService!.Start();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region 正向受控服务 (TCP Listen 模式)

        private async Task<bool> StartListeningAsync()
        {
            try
            {
                string nodeName = string.IsNullOrWhiteSpace(_options.NodeName)
                    ? $"Slave-{Environment.MachineName}"
                    : _options.NodeName;

                _terminal = new RpcTerminal(new TerminalInfo { Name = nodeName });
                _addon = new BytesRpcTerminalAddon(_terminal);

                _tcpServer = new TcpServer
                {
                    Host = _options.ListenHost,
                    Port = _options.ListenPort
                };

                _addon.BindServer(_tcpServer);
                RegisterLocalServices(nodeName);

                _tcpServer.ClientConnected += (s, e) =>
                {
                    _connectedMasters.TryAdd(e.Client, true);
                    MasterConnected?.Invoke(this, e.Client);
                    ConnectionStatusChanged?.Invoke(this, true);
                };

                _tcpServer.ClientDisconnected += (s, e) =>
                {
                    _connectedMasters.TryRemove(e.Client, out _);
                    MasterDisconnected?.Invoke(this, e.Client);
                    if (_connectedMasters.IsEmpty)
                    {
                        _inputService?.ResetInputState();
                        ConnectionStatusChanged?.Invoke(this, false);
                    }
                };

                await _tcpServer.StartAsync().ConfigureAwait(false);
                _screenService!.Start();

                ConnectionStatusChanged?.Invoke(this, true);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #endregion

        #region 反向穿透连出 (TCP Connect 模式)

        private async Task<bool> ConnectInternalAsync()
        {
            try
            {
                string nodeName = string.IsNullOrWhiteSpace(_options.NodeName)
                    ? $"Slave-{Environment.MachineName}"
                    : _options.NodeName;

                _terminal = new RpcTerminal(new TerminalInfo { Name = nodeName });
                _addon = new BytesRpcTerminalAddon(_terminal);

                _client = new TcpClient
                {
                    Host = _options.MasterHost,
                    Port = _options.MasterPort
                };

                _addon.BindClient(_client);
                RegisterLocalServices(nodeName);

                _client.OnDisconnected += OnDisconnected;

                var connectResult = await _client.ConnectAsync(new ConnectArgument { Timeout = 10000 });
                if (!connectResult.IsSuccess)
                {
                    ScheduleReconnect();
                    return false;
                }

                _screenService!.Start();
                NotifyMasterOnlineWithRetry(_client);

                ConnectionStatusChanged?.Invoke(this, true);
                return true;
            }
            catch (Exception)
            {
                ScheduleReconnect();
                return false;
            }
        }

        private void NotifyMasterOnlineWithRetry(BytesClient targetClient)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(200).ConfigureAwait(false);
                for (int i = 0; i < 10; i++)
                {
                    if (_isDisposed || !targetClient.IsConnected) break;
                    try
                    {
                        var masterService = _addon?.QueryService<IMasterScreenService>(nameof(MasterScreenService), targetClient);
                        if (masterService != null)
                        {
                            var topo = _screenService?.ScreenTopology;
                            masterService.RegisterSlaveNode(new SlaveNodeRegistrationDto
                            {
                                SlaveId = _options.NodeName,
                                MachineName = Environment.MachineName,
                                OsVersion = Environment.OSVersion.ToString(),
                                ShareMode = _options.ShareMode,
                                DisplayWidth = topo?.Width ?? 1920,
                                DisplayHeight = topo?.Height ?? 1080,
                                Note = _options.NodeName,
                                LocalDeviceId = LocalDeviceId
                            });
                            break;
                        }
                    }
                    catch
                    {
                        await Task.Delay(400).ConfigureAwait(false);
                    }
                }
            });
        }

        private void OnDisconnected(object? sender, EventArgs e)
        {
            _screenService?.Stop();
            _inputService?.ResetInputState();

            ConnectionStatusChanged?.Invoke(this, false);

            if (!_isDisposed && _options.AutoReconnect && !_options.UseP2P && _options.TransportMode == NetworkTransportMode.Connect)
            {
                ScheduleReconnect();
            }
        }

        private void ScheduleReconnect()
        {
            if (_isDisposed || !_options.AutoReconnect) return;
            if (_options.UseP2P || _options.TransportMode != NetworkTransportMode.Connect) return;

            var token = _reconnectCts?.Token ?? CancellationToken.None;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(_options.ReconnectIntervalMs, token);
                    if (!token.IsCancellationRequested && !_isDisposed)
                    {
                        await ConnectInternalAsync();
                    }
                }
                catch (OperationCanceledException) { }
            }, token);
        }

        #endregion

        /// <summary>
        /// 断开连接并释放资源
        /// </summary>
        public void Stop()
        {
            Task.Run(async () => await StopAsync()).GetAwaiter().GetResult();
        }

        public async Task StopAsync()
        {
            TcpServer? serverToClose = null;
            BytesClient? clientToClose = null;
            MixP2PNode? mixNodeToClose = null;
            MixP2PBytesClient[] p2pAdapters;

            lock (_lock)
            {
                _reconnectCts?.Cancel();
                _screenService?.Stop();
                _inputService?.ResetInputState();

                if (_tcpServer != null)
                {
                    serverToClose = _tcpServer;
                    _tcpServer = null;
                }

                if (_client != null)
                {
                    clientToClose = _client;
                    _client = null;
                }

                p2pAdapters = _connectedMasters.Keys.OfType<MixP2PBytesClient>().ToArray();
                _connectedMasters.Clear();

                if (_mixP2PNode != null)
                {
                    mixNodeToClose = _mixP2PNode;
                    _mixP2PNode = null;
                }

                _addon?.Dispose();
                _addon = null;
                _terminal = null;
            }

            if (serverToClose != null)
            {
                try
                {
                    await serverToClose.CloseAsync().ConfigureAwait(false);
                }
                catch { }
                serverToClose.Dispose();
            }

            if (clientToClose != null)
            {
                clientToClose.OnDisconnected -= OnDisconnected;
                try { clientToClose.Disconnect(); } catch { }
                try { clientToClose.Dispose(); } catch { }
            }

            foreach (var p2p in p2pAdapters)
            {
                try
                {
                    if (p2p.IsConnected)
                    {
                        await p2p.DisconnectAsync(new DisconnectArgument(DisconnectionReasonCode.Active)).ConfigureAwait(false);
                    }
                }
                catch { }
                try { p2p.Dispose(); } catch { }
            }

            if (mixNodeToClose != null)
            {
                try { await mixNodeToClose.StopAsync().ConfigureAwait(false); } catch { }
                try { mixNodeToClose.Dispose(); } catch { }
            }

            ConnectionStatusChanged?.Invoke(this, false);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Stop();
            _screenService?.Dispose();
        }
    }
}
