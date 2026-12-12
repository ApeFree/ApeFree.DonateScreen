using ApeFree.DonateScreen.Contracts;
using ApeFree.MixP2P.Options;
using System.Collections.Generic;

namespace ApeFree.DonateScreen.Master
{
    /// <summary>
    /// Master 节点监听与配置参数
    /// </summary>
    public class ScreenMasterOptions
    {
        /// <summary>
        /// 网络通信传输模式：Listen 监听端口等待受控端连入；Connect 主动连向目标受控端 (默认 Listen)
        /// </summary>
        public NetworkTransportMode TransportMode { get; set; } = NetworkTransportMode.Listen;

        /// <summary>
        /// 本地监听绑定的 Host 地址 (Listen 模式生效，默认 0.0.0.0 监听所有网卡)
        /// </summary>
        public string ListenHost { get; set; } = "0.0.0.0";

        /// <summary>
        /// 本地服务监听端口 (Listen 模式生效，默认 9822)
        /// </summary>
        public int ListenPort { get; set; } = 9822;

        /// <summary>
        /// 目标 Slave 主机地址 (Connect 模式生效，默认 127.0.0.1)
        /// </summary>
        public string TargetHost { get; set; } = "127.0.0.1";

        /// <summary>
        /// 目标 Slave 端口 (Connect 模式生效，默认 9822)
        /// </summary>
        public int TargetPort { get; set; } = 9822;

        /// <summary>
        /// Master 节点标识名称
        /// </summary>
        public string NodeName { get; set; } = "MasterNode";

        /// <summary>
        /// 是否开启断线自动重连 (Connect 模式生效，默认 true)
        /// </summary>
        public bool AutoReconnect { get; set; } = true;

        /// <summary>
        /// 重连间隔时间 (毫秒，默认 3000ms)
        /// </summary>
        public int ReconnectIntervalMs { get; set; } = 3000;

        /// <summary>
        /// 是否启用 MixP2P 设备号点对点连接模式
        /// </summary>
        public bool UseP2P { get; set; }

        /// <summary>
        /// 目标 Slave 节点的设备号（不含产品前缀；若在 MixP2P 模式下预设了目标设备号，StartAsync 将自动建链）
        /// </summary>
        public string? TargetDeviceId { get; set; }

        /// <summary>
        /// 本机（Master）可选设备号（若留空则自动生成高熵临时 ID）
        /// </summary>
        public string? DeviceId { get; set; }

        /// <summary>
        /// 配对接入密码（映射为 MixP2P PreSharedKey；留空或空白字符串表示无密模式）
        /// </summary>
        public string? AccessCode { get; set; }

        /// <summary>
        /// MQTT 信令服务器地址（默认 "broker.emqx.io"）
        /// </summary>
        public string MqttHost { get; set; } = MqttSignalingOptions.DefaultBrokerHost;

        /// <summary>
        /// MQTT 信令服务器端口（默认 1883）
        /// </summary>
        public int MqttPort { get; set; } = MqttSignalingOptions.DefaultBrokerPort;

        /// <summary>
        /// MQTT 是否启用 TLS 加密传输
        /// </summary>
        public bool MqttUseTls { get; set; }

        /// <summary>
        /// MQTT 认证用户名（可选）
        /// </summary>
        public string? MqttUsername { get; set; }

        /// <summary>
        /// MQTT 认证密码（可选）
        /// </summary>
        public string? MqttPassword { get; set; }

        /// <summary>
        /// 是否接受任意服务端 TLS 证书（仅限受信任内网自签名证书场景）
        /// </summary>
        public bool MqttDangerousAcceptAnyServerCertificate { get; set; }

        /// <summary>
        /// 可选的 STUN 服务器列表；为 null 时使用 MixP2P 默认公共 STUN 服务器
        /// </summary>
        public List<string>? StunServers { get; set; }

        /// <summary>
        /// TURN 中继服务器配置列表（复杂对称 NAT 环境下兜底使用）
        /// </summary>
        public List<TurnServerConfig> TurnServers { get; set; } = new List<TurnServerConfig>();
    }
}
