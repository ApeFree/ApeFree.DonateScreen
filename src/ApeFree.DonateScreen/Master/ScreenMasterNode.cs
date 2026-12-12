using ApeFree.ApeRpc;
using ApeFree.ApeRpc.BytesIO;
using ApeFree.DonateScreen.Contracts;
using ApeFree.DonateScreen.Slave;
using ApeFree.MixP2P.BytesIO;
using ApeFree.MixP2P.Core;
using STTech.BytesIO.Core;
using STTech.BytesIO.Tcp;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApeFree.DonateScreen.Master
{
    /// <summary>
    /// Master 主控端服务监听与控制节点。
    /// 负责开启 TCP 监听等待受控端连入（反向模式）、主动向指定的受控端发起 TCP 连接（正向模式），
    /// 或通过 MixP2P 输入设备号建立点对点连接，管理连入的 Slave 客户端并提供动态服务代理。
    /// </summary>
    public class ScreenMasterNode : IDisposable
    {
        private readonly ScreenMasterOptions _options;
        private readonly object _lock = new();
        private readonly ConcurrentDictionary<string, TcpClient> _outboundClients = new();
        private readonly ConcurrentDictionary<MixP2PBytesClient, string> _p2pClients = new();
        private RpcTerminal? _terminal;
        private TcpServer? _tcpServer;
        private TcpClient? _tcpClient;
        private MixP2PNode? _mixP2PNode;
        private string? _activeMixP2PConfigSignature;
        private BytesRpcTerminalAddon? _addon;
        private MasterScreenService? _masterService;
        private readonly SlaveSessionManager _sessionManager = new();
        private CancellationTokenSource? _initialConnectCts;
        private bool _isDisposed;

        /// <summary>
        /// Slave 会话管理器
        /// </summary>
        public SlaveSessionManager SessionManager => _sessionManager;

        /// <summary>
        /// 是否正在运行（Listen 模式下为监听状态，Connect 模式下为客户端连接状态，MixP2P 模式下为信令节点运行状态）
        /// </summary>
        public bool IsRunning => (_tcpServer != null && _tcpServer.IsListening) ||
                                 (_tcpClient != null && _tcpClient.IsConnected) ||
                                 (_mixP2PNode != null && _mixP2PNode.IsRunning);

        /// <summary>
        /// 获取当前 Master 本地节点的 MixP2P 设备号（不含产品前缀）
        /// </summary>
        public string? LocalDeviceId { get; private set; }

        /// <summary>
        /// 配置参数
        /// </summary>
        public ScreenMasterOptions Options => _options;

        public ScreenMasterNode(ScreenMasterOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        private void EnsureTerminalInitialized()
        {
            if (_terminal != null && _addon != null) return;

            lock (_lock)
            {
                if (_terminal != null && _addon != null) return;

                _terminal = new RpcTerminal(new TerminalInfo { Name = _options.NodeName });
                _addon = new BytesRpcTerminalAddon(_terminal);

                if (_masterService == null)
                {
                    _masterService = new MasterScreenService();
                    _masterService.SlaveRegistered += OnSlaveReportedRegistration;
                }
                _terminal.RegisterService(_masterService);
            }
        }

        /// <summary>
        /// 启动 Master 节点（按配置选择开放本地 TCP 监听、主动 TCP 直连或 MixP2P 设备号连接）
        /// </summary>
        public async Task<bool> StartAsync()
        {
            EnsureTerminalInitialized();

            if (_options.UseP2P)
            {
                return await StartP2PAsync().ConfigureAwait(false);
            }
            else if (_options.TransportMode == NetworkTransportMode.Connect)
            {
                return await StartConnectAsync().ConfigureAwait(false);
            }
            else
            {
                return await StartListeningAsync().ConfigureAwait(false);
            }
        }

        #region MixP2P 设备号连接模式

        private static string BuildMixP2PConfigSignature(ScreenMasterOptions opts)
        {
            var turnSig = opts.TurnServers == null
                ? string.Empty
                : string.Join(";", opts.TurnServers.Select(t => $"{t.Uri}|{t.Username}|{t.Password}"));
            var stunSig = opts.StunServers == null
                ? "<default>"
                : string.Join(",", opts.StunServers);
            return $"{opts.MqttHost}:{opts.MqttPort}|{opts.MqttUseTls}|{opts.MqttUsername}|{opts.MqttDangerousAcceptAnyServerCertificate}|{opts.AccessCode ?? string.Empty}|{stunSig}|{turnSig}";
        }

        private async Task EnsureMixP2PNodeAsync(ScreenMasterOptions networkOptions, CancellationToken cancellationToken = default)
        {
            EnsureTerminalInitialized();
            var desiredSig = BuildMixP2PConfigSignature(networkOptions);

            if (_mixP2PNode != null && _mixP2PNode.IsRunning && string.Equals(_activeMixP2PConfigSignature, desiredSig, StringComparison.Ordinal))
            {
                return;
            }

            if (_mixP2PNode != null)
            {
                if (!_p2pClients.IsEmpty && !string.Equals(_activeMixP2PConfigSignature, desiredSig, StringComparison.Ordinal))
                {
                    foreach (var active in _p2pClients.Keys.ToArray())
                    {
                        try { await active.DisconnectAsync().ConfigureAwait(false); } catch { }
                        try { active.Dispose(); } catch { }
                    }
                    _p2pClients.Clear();
                }

                try { await _mixP2PNode.StopAsync().ConfigureAwait(false); } catch { }
                _mixP2PNode.Dispose();
                _mixP2PNode = null;
            }

            var rawLocalId = string.IsNullOrWhiteSpace(networkOptions.DeviceId)
                ? $"M_{DeviceIdentityHelper.GenerateDeviceId(8)}"
                : DeviceIdentityHelper.StripProductPrefix(DeviceIdentityHelper.ProductPrefixes.DonateScreen, networkOptions.DeviceId.Trim());
            LocalDeviceId = rawLocalId;
            var scopedLocalId = DeviceIdentityHelper.FormatScopedTerminalId(DeviceIdentityHelper.ProductPrefixes.DonateScreen, rawLocalId);

            var mixOptions = MixP2PByteRpcDefaults.CreateOptions(
                mqttHost: networkOptions.MqttHost,
                mqttPort: networkOptions.MqttPort,
                useTls: networkOptions.MqttUseTls,
                mqttUsername: networkOptions.MqttUsername,
                mqttPassword: networkOptions.MqttPassword,
                accessCode: networkOptions.AccessCode,
                dangerousAcceptAnyServerCertificate: networkOptions.MqttDangerousAcceptAnyServerCertificate,
                stunServers: networkOptions.StunServers,
                turnServers: networkOptions.TurnServers);

            var node = new MixP2PNode(scopedLocalId, mixOptions);
            await node.StartAsync(cancellationToken).ConfigureAwait(false);

            _mixP2PNode = node;
            _activeMixP2PConfigSignature = desiredSig;
        }

        private async Task<bool> StartP2PAsync()
        {
            await EnsureMixP2PNodeAsync(_options).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(_options.TargetDeviceId))
            {
                var session = await ConnectToP2PSlaveAsync(_options.TargetDeviceId, _options.AccessCode).ConfigureAwait(false);
                if (session == null && _options.AutoReconnect)
                {
                    StartP2PReconnectLoop(_options.TargetDeviceId!, _options.AccessCode);
                }
            }

            return true;
        }

        /// <summary>
        /// 主动通过设备号向目标 MixP2P Slave 节点发起连接并创建远程会话
        /// </summary>
        public async Task<SlaveSession?> ConnectToP2PSlaveAsync(
            string targetDeviceId,
            string? accessCode = null,
            ScreenMasterOptions? updatedNetworkOptions = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(targetDeviceId))
            {
                throw new ArgumentException("目标设备号不能为空。", nameof(targetDeviceId));
            }

            var effectiveOpts = updatedNetworkOptions ?? _options;
            if (accessCode != null)
            {
                effectiveOpts.AccessCode = accessCode;
            }
            effectiveOpts.TargetDeviceId = targetDeviceId;

            await EnsureMixP2PNodeAsync(effectiveOpts, cancellationToken).ConfigureAwait(false);

            var rawTargetId = DeviceIdentityHelper.StripProductPrefix(DeviceIdentityHelper.ProductPrefixes.DonateScreen, targetDeviceId.Trim());
            var scopedTargetId = DeviceIdentityHelper.FormatScopedTerminalId(DeviceIdentityHelper.ProductPrefixes.DonateScreen, rawTargetId);

            var client = new MixP2PBytesClient(_mixP2PNode!, scopedTargetId, disconnectOnReconnecting: true, ownsP2PClient: true);
            _addon!.BindClient(client);
            _p2pClients[client] = rawTargetId;

            client.OnDisconnected += (s, e) =>
            {
                _p2pClients.TryRemove(client, out _);
                HandleClientDisconnected(client);
                _ = Task.Run(() =>
                {
                    try { client.Dispose(); } catch { }
                });
            };

            var timeoutMs = _mixP2PNode!.Options.HandshakeTimeoutMs;
            var res = await client.ConnectAsync(new ConnectArgument { Timeout = timeoutMs, CancellationToken = cancellationToken }).ConfigureAwait(false);
            if (res.IsSuccess && client.IsConnected)
            {
                _initialConnectCts?.Cancel();
                await HandleClientConnectedCoreAsync(client).ConfigureAwait(false);
                string sessionId = client.GetHashCode().ToString();
                return _sessionManager.GetSession(sessionId);
            }

            _p2pClients.TryRemove(client, out _);
            _addon.UnbindClient(client);
            client.Dispose();
            return null;
        }

        private void StartP2PReconnectLoop(string targetDeviceId, string? accessCode)
        {
            _initialConnectCts?.Cancel();
            _initialConnectCts = new CancellationTokenSource();
            var token = _initialConnectCts.Token;

            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && !_isDisposed && IsRunning)
                {
                    try
                    {
                        await Task.Delay(Math.Max(1000, _options.ReconnectIntervalMs), token).ConfigureAwait(false);
                        if (token.IsCancellationRequested || _isDisposed || !IsRunning) break;

                        if (_p2pClients.Values.Any(id => string.Equals(id, targetDeviceId, StringComparison.OrdinalIgnoreCase)))
                        {
                            break;
                        }

                        var session = await ConnectToP2PSlaveAsync(targetDeviceId, accessCode, null, token).ConfigureAwait(false);
                        if (session != null)
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }
                }
            }, token);
        }

        #endregion

        #region 服务端监听 (TCP Listen 模式)

        private async Task<bool> StartListeningAsync()
        {
            lock (_lock)
            {
                _tcpServer = new TcpServer
                {
                    Host = _options.ListenHost,
                    Port = _options.ListenPort
                };

                _addon!.BindServer(_tcpServer);

                _tcpServer.ClientConnected += (s, e) => HandleClientConnected(e.Client);
                _tcpServer.ClientDisconnected += (s, e) => HandleClientDisconnected(e.Client);
            }

            await _tcpServer!.StartAsync().ConfigureAwait(false);
            return true;
        }

        #endregion

        #region 主动直连 (TCP Connect 模式)

        private async Task<bool> StartConnectAsync()
        {
            _tcpClient = new TcpClient
            {
                Host = _options.TargetHost,
                Port = _options.TargetPort
            };

            _addon!.BindClient(_tcpClient);

            if (_options.AutoReconnect)
            {
                _tcpClient.UseAutoReconnect(_options.ReconnectIntervalMs, 0);
            }

            _tcpClient.OnConnectedSuccessfully += (s, e) => HandleClientConnected(_tcpClient);
            _tcpClient.OnDisconnected += (s, e) => HandleClientDisconnected(_tcpClient);

            var connResult = await _tcpClient.ConnectAsync();
            return connResult.IsSuccess;
        }

        /// <summary>
        /// 主动向指定的目标 Slave 节点发起 TCP 直连，并加入管理列表
        /// </summary>
        public async Task<SlaveSession?> ConnectToSlaveAsync(string host, int port)
        {
            EnsureTerminalInitialized();

            var client = new TcpClient
            {
                Host = host,
                Port = port
            };

            _addon!.BindClient(client);

            if (_options.AutoReconnect)
            {
                client.UseAutoReconnect(_options.ReconnectIntervalMs, 0);
            }

            string clientKey = $"{host}:{port}";
            _outboundClients[clientKey] = client;

            client.OnConnectedSuccessfully += (s, e) => HandleClientConnected(client);
            client.OnDisconnected += (s, e) => HandleClientDisconnected(client);

            var result = await client.ConnectAsync();
            if (result.IsSuccess)
            {
                string sessionId = client.GetHashCode().ToString();
                return _sessionManager.GetSession(sessionId);
            }

            return null;
        }

        #endregion

        private void HandleClientConnected(BytesClient client)
        {
            _ = HandleClientConnectedCoreAsync(client);
        }

        private async Task HandleClientConnectedCoreAsync(BytesClient client)
        {
            string sessionId = client.GetHashCode().ToString();
            string remoteAddress;
            string? knownRemoteDeviceId = null;
            if (client is TcpClient tcp)
            {
                remoteAddress = $"{tcp.Host}:{tcp.Port}";
            }
            else if (client is MixP2PBytesClient mixClient)
            {
                knownRemoteDeviceId = DeviceIdentityHelper.StripProductPrefix(DeviceIdentityHelper.ProductPrefixes.DonateScreen, mixClient.RemoteTerminalId);
                remoteAddress = $"P2P:{knownRemoteDeviceId}";
            }
            else
            {
                remoteAddress = "RemoteClient";
            }

            var session = new SlaveSession(sessionId, client, remoteAddress);
            if (!string.IsNullOrWhiteSpace(knownRemoteDeviceId))
            {
                session.Info.LocalDeviceId = knownRemoteDeviceId;
            }
            _sessionManager.AddOrUpdate(session);

            // 等待对端服务注册完成并获取透明 RPC 代理
            await Task.Delay(50).ConfigureAwait(false);

            try
            {
                if (_addon != null && client.IsConnected)
                {
                    var screenProxy = _addon.QueryService<IScreenShareService>(nameof(ScreenShareService), client);
                    if (screenProxy != null)
                    {
                        session.BindScreenService(screenProxy);

                        try
                        {
                            var regInfo = screenProxy.GetRegistrationInfo();
                            if (regInfo != null)
                            {
                                if (string.IsNullOrWhiteSpace(regInfo.LocalDeviceId) && !string.IsNullOrWhiteSpace(knownRemoteDeviceId))
                                {
                                    regInfo.LocalDeviceId = knownRemoteDeviceId;
                                }
                                session.Info = regInfo;
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[Master Warning] GetRegistrationInfo: {ex.Message}");
                        }
                    }

                    if (session.Info.ShareMode == ScreenShareMode.FullControl)
                    {
                        try
                        {
                            var inputProxy = _addon.QueryService<IInputControlService>(nameof(InputControlService), client);
                            session.InputService = inputProxy;
                        }
                        catch
                        {
                            session.InputService = null;
                        }
                    }
                    else
                    {
                        session.InputService = null;
                    }

                    _sessionManager.AddOrUpdate(session);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Master Error] QueryService failed: {ex.Message}");
                _sessionManager.AddOrUpdate(session);
            }
        }

        private void OnSlaveReportedRegistration(object? sender, SlaveNodeRegistrationDto e)
        {
            if (e == null) return;

            foreach (var session in _sessionManager.Sessions)
            {
                if (session.Info.SlaveId == e.SlaveId || session.Info.MachineName == e.MachineName || _sessionManager.Sessions.Count == 1)
                {
                    if (string.IsNullOrWhiteSpace(e.LocalDeviceId) && !string.IsNullOrWhiteSpace(session.Info.LocalDeviceId))
                    {
                        e.LocalDeviceId = session.Info.LocalDeviceId;
                    }
                    session.Info = e;
                    if (e.ShareMode == ScreenShareMode.ViewOnly)
                    {
                        session.InputService = null;
                    }
                    _sessionManager.AddOrUpdate(session);
                    return;
                }
            }

            foreach (var session in _sessionManager.Sessions)
            {
                if (string.IsNullOrEmpty(session.Info.Note) || session.Info.SlaveId == session.SessionId)
                {
                    if (string.IsNullOrWhiteSpace(e.LocalDeviceId) && !string.IsNullOrWhiteSpace(session.Info.LocalDeviceId))
                    {
                        e.LocalDeviceId = session.Info.LocalDeviceId;
                    }
                    session.Info = e;
                    if (e.ShareMode == ScreenShareMode.ViewOnly)
                    {
                        session.InputService = null;
                    }
                    _sessionManager.AddOrUpdate(session);
                    break;
                }
            }
        }

        private void HandleClientDisconnected(BytesClient client)
        {
            try { _addon?.UnbindClient(client); } catch { }
            string sessionId = client.GetHashCode().ToString();
            var removed = _sessionManager.Remove(sessionId);
            if (removed != null)
            {
                try { (removed.ScreenService as BytesJsonRpcProxy)?.Dispose(); } catch { }
                try { (removed.InputService as BytesJsonRpcProxy)?.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 异步停止服务监听与所有连接并释放资源
        /// </summary>
        public async Task StopAsync()
        {
            TcpServer? serverToClose = null;
            TcpClient? clientToClose = null;
            MixP2PNode? mixNodeToClose = null;
            MixP2PBytesClient[] p2pClientsToClose;

            lock (_lock)
            {
                _initialConnectCts?.Cancel();
                _initialConnectCts = null;

                if (_tcpServer != null)
                {
                    serverToClose = _tcpServer;
                    _tcpServer = null;
                }

                if (_tcpClient != null)
                {
                    clientToClose = _tcpClient;
                    _tcpClient = null;
                }

                p2pClientsToClose = _p2pClients.Keys.ToArray();
                _p2pClients.Clear();

                if (_mixP2PNode != null)
                {
                    mixNodeToClose = _mixP2PNode;
                    _mixP2PNode = null;
                    _activeMixP2PConfigSignature = null;
                }

                foreach (var kvp in _outboundClients)
                {
                    try
                    {
                        kvp.Value.Disconnect();
                        kvp.Value.Dispose();
                    }
                    catch { }
                }
                _outboundClients.Clear();

                if (_masterService != null)
                {
                    _masterService.SlaveRegistered -= OnSlaveReportedRegistration;
                    _masterService = null;
                }

                _sessionManager.Clear();

                try
                {
                    _addon?.Dispose();
                }
                catch { }
                _addon = null;
                _terminal = null;
            }

            if (serverToClose != null)
            {
                try
                {
                    using var cts = new CancellationTokenSource(2000);
                    var closeTask = serverToClose.CloseAsync();
                    await Task.WhenAny(closeTask, Task.Delay(2000, cts.Token)).ConfigureAwait(false);
                }
                catch { }
                finally
                {
                    try { serverToClose.Dispose(); } catch { }
                }
            }

            if (clientToClose != null)
            {
                try
                {
                    clientToClose.Disconnect();
                    clientToClose.Dispose();
                }
                catch { }
            }

            foreach (var p2pClient in p2pClientsToClose)
            {
                try
                {
                    if (p2pClient.IsConnected)
                    {
                        await p2pClient.DisconnectAsync(new DisconnectArgument(DisconnectionReasonCode.Active)).ConfigureAwait(false);
                    }
                }
                catch { }
                try { p2pClient.Dispose(); } catch { }
            }

            if (mixNodeToClose != null)
            {
                try { await mixNodeToClose.StopAsync().ConfigureAwait(false); } catch { }
                try { mixNodeToClose.Dispose(); } catch { }
            }
        }

        public void Stop()
        {
            Task.Run(async () => await StopAsync()).GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Stop();
        }
    }
}
