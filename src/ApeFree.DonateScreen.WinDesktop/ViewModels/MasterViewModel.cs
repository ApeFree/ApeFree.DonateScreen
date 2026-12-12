using ApeFree.DonateScreen.Contracts;
using ApeFree.DonateScreen.Master;
using ApeFree.DonateScreen.WinDesktop.Views;
using ApeFree.MixP2P.BytesIO;
using ApeFree.MixP2P.Options;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;

namespace ApeFree.DonateScreen.WinDesktop.ViewModels
{
    public class MasterViewModel : INotifyPropertyChanged
    {
        private ScreenMasterNode? _masterNode;
        private bool _isP2PMode = true;
        private bool _isTcpMode = false;
        private string _targetDeviceId = string.Empty;
        private string _targetAccessCode = string.Empty;
        private string _mqttHost = MqttSignalingOptions.DefaultBrokerHost;
        private int _mqttPort = MqttSignalingOptions.DefaultBrokerPort;
        private bool _mqttUseTls;
        private string _mqttUsername = string.Empty;
        private string _mqttPassword = string.Empty;
        private bool _mqttDangerousAcceptAnyServerCertificate;
        private string _turnServerSpec = string.Empty;

        private int _listenPort = 9822;
        private bool _isListening = false;
        private string _statusText = "就绪 (等待连接或启动监听)";

        private string _targetHost = "127.0.0.1";
        private int _targetPort = 9822;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsP2PMode
        {
            get => _isP2PMode;
            set
            {
                _isP2PMode = value;
                _isTcpMode = !value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTcpMode));
                OnPropertyChanged(nameof(ActionButtonText));
            }
        }

        public bool IsTcpMode
        {
            get => _isTcpMode;
            set
            {
                _isTcpMode = value;
                _isP2PMode = !value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsP2PMode));
                OnPropertyChanged(nameof(ActionButtonText));
            }
        }

        public string TargetDeviceId
        {
            get => _targetDeviceId;
            set { _targetDeviceId = value; OnPropertyChanged(); }
        }

        public string TargetAccessCode
        {
            get => _targetAccessCode;
            set { _targetAccessCode = value; OnPropertyChanged(); }
        }

        public string MqttHost
        {
            get => _mqttHost;
            set { _mqttHost = value; OnPropertyChanged(); }
        }

        public int MqttPort
        {
            get => _mqttPort;
            set { _mqttPort = value; OnPropertyChanged(); }
        }

        public bool MqttUseTls
        {
            get => _mqttUseTls;
            set { _mqttUseTls = value; OnPropertyChanged(); }
        }

        public string MqttUsername
        {
            get => _mqttUsername;
            set { _mqttUsername = value; OnPropertyChanged(); }
        }

        public string MqttPassword
        {
            get => _mqttPassword;
            set { _mqttPassword = value; OnPropertyChanged(); }
        }

        public bool MqttDangerousAcceptAnyServerCertificate
        {
            get => _mqttDangerousAcceptAnyServerCertificate;
            set { _mqttDangerousAcceptAnyServerCertificate = value; OnPropertyChanged(); }
        }

        public string TurnServerSpec
        {
            get => _turnServerSpec;
            set { _turnServerSpec = value; OnPropertyChanged(); }
        }

        public int ListenPort
        {
            get => _listenPort;
            set { _listenPort = value; OnPropertyChanged(); }
        }

        public string TargetHost
        {
            get => _targetHost;
            set { _targetHost = value; OnPropertyChanged(); }
        }

        public int TargetPort
        {
            get => _targetPort;
            set { _targetPort = value; OnPropertyChanged(); }
        }

        public bool IsListening
        {
            get => _isListening;
            set
            {
                _isListening = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ActionButtonText));
            }
        }

        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        public string ActionButtonText => IsListening ? "停止服务" : "启动监听 (Listen)";

        /// <summary>
        /// 当前接入的 Slave 设备动态集合
        /// </summary>
        public ObservableCollection<SlaveSession> SlaveDevices { get; } = new();

        /// <summary>
        /// 是否有已接入的 Slave 设备
        /// </summary>
        public bool HasSlaveDevices => SlaveDevices.Count > 0;

        /// <summary>
        /// 是否无任何 Slave 设备接入
        /// </summary>
        public bool HasNoSlaveDevices => SlaveDevices.Count == 0;

        private ScreenMasterOptions BuildMasterOptions(bool useP2P)
        {
            var options = new ScreenMasterOptions
            {
                TransportMode = NetworkTransportMode.Listen,
                ListenHost = "0.0.0.0",
                ListenPort = ListenPort,
                NodeName = $"Master-{Environment.MachineName}",
                UseP2P = useP2P,
                TargetDeviceId = TargetDeviceId?.Trim(),
                AccessCode = TargetAccessCode?.Trim(),
                MqttHost = string.IsNullOrWhiteSpace(MqttHost) ? MqttSignalingOptions.DefaultBrokerHost : MqttHost.Trim(),
                MqttPort = MqttPort > 0 ? MqttPort : MqttSignalingOptions.DefaultBrokerPort,
                MqttUseTls = MqttUseTls,
                MqttUsername = string.IsNullOrWhiteSpace(MqttUsername) ? null : MqttUsername.Trim(),
                MqttPassword = string.IsNullOrEmpty(MqttPassword) ? null : MqttPassword,
                MqttDangerousAcceptAnyServerCertificate = MqttDangerousAcceptAnyServerCertificate
            };

            if (MixP2PByteRpcDefaults.TryParseTurnServer(TurnServerSpec, out var turnCfg) && turnCfg != null)
            {
                options.TurnServers.Add(turnCfg);
            }

            return options;
        }

        private void EnsureMasterNodeInitialized(bool useP2P)
        {
            if (_masterNode == null)
            {
                var options = BuildMasterOptions(useP2P);
                _masterNode = new ScreenMasterNode(options);

                _masterNode.SessionManager.SlaveConnected += (s, session) =>
                {
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        if (!SlaveDevices.Contains(session))
                        {
                            SlaveDevices.Add(session);
                            NotifyDevicesStateChanged();
                        }
                    });
                };

                _masterNode.SessionManager.SlaveDisconnected += (s, session) =>
                {
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        SlaveDevices.Remove(session);
                        NotifyDevicesStateChanged();
                    });
                };

                _masterNode.SessionManager.SlaveUpdated += (s, session) =>
                {
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        int index = SlaveDevices.IndexOf(session);
                        if (index >= 0)
                        {
                            SlaveDevices[index] = session;
                        }
                        NotifyDevicesStateChanged();
                    });
                };
            }
        }

        public async Task ToggleListenAsync()
        {
            if (IsListening)
            {
                await StopAsync();
            }
            else
            {
                await StartAsync();
            }
        }

        public async Task StartAsync()
        {
            StatusText = $"正在启动端口 {ListenPort} 监听...";
            EnsureMasterNodeInitialized(useP2P: false);

            bool started = await _masterNode!.StartAsync();
            IsListening = started;
            StatusText = started
                ? $"正在监听 0.0.0.0:{ListenPort} (等待 Slave 接入...)"
                : "服务启动失败，请检查网络配置或端口占用情况";
        }

        /// <summary>
        /// 通过输入目标设备号建立 MixP2P 点对点连接并加入控制列表
        /// </summary>
        public async Task ConnectP2PSlaveAsync()
        {
            var rawId = DeviceIdentityHelper.StripProductPrefix(
                DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                TargetDeviceId?.Trim());

            if (!DeviceIdentityHelper.TryValidateDeviceId(rawId, out var err))
            {
                StatusText = $"设备号无效: {err}";
                return;
            }

            EnsureMasterNodeInitialized(useP2P: true);
            StatusText = $"正在向设备 [{rawId}] 发送信令并建立 MixP2P 通道...";

            try
            {
                var netOpts = BuildMasterOptions(useP2P: true);
                var session = await _masterNode!.ConnectToP2PSlaveAsync(rawId, netOpts.AccessCode, netOpts);
                if (session != null)
                {
                    StatusText = $"已通过 MixP2P 成功连接设备 [{rawId}]";
                }
                else
                {
                    StatusText = $"连接设备 [{rawId}] 失败（请检查设备是否在线、密码及 MQTT 配置）";
                }
            }
            catch (Exception ex)
            {
                StatusText = $"连接设备 [{rawId}] 异常: {ex.Message}";
            }
        }

        /// <summary>
        /// 主动向指定的目标 Slave 节点发起 TCP 直连并加入控制列表
        /// </summary>
        public async Task ConnectToSlaveAsync()
        {
            EnsureMasterNodeInitialized(useP2P: false);
            StatusText = $"正在连接受控端 {TargetHost}:{TargetPort}...";

            var session = await _masterNode!.ConnectToSlaveAsync(TargetHost.Trim(), TargetPort);
            if (session != null)
            {
                StatusText = $"成功直连受控端 {TargetHost}:{TargetPort}";
            }
            else
            {
                StatusText = $"连接 {TargetHost}:{TargetPort} 失败，已加入后台自动重试队列";
            }
        }

        public async Task StopAsync()
        {
            StatusText = "正在停止服务...";
            if (_masterNode != null)
            {
                await _masterNode.StopAsync();
                _masterNode.Dispose();
                _masterNode = null;
            }
            IsListening = false;
            SlaveDevices.Clear();
            NotifyDevicesStateChanged();
            StatusText = "服务已停止";
        }

        public void Stop()
        {
            Task.Run(async () => await StopAsync()).GetAwaiter().GetResult();
        }

        private void NotifyDevicesStateChanged()
        {
            OnPropertyChanged(nameof(HasSlaveDevices));
            OnPropertyChanged(nameof(HasNoSlaveDevices));
        }

        /// <summary>
        /// 打开选中的 Slave 设备的远程控制视窗
        /// </summary>
        public void OpenRemoteViewer(SlaveSession session)
        {
            if (session == null) return;
            var window = new RemoteViewerWindow(session);
            window.Show();
        }

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
