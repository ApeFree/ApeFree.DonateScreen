using ApeFree.DonateScreen.Contracts;
using ApeFree.MixP2P.Options;
using System.Collections.Generic;

namespace ApeFree.DonateScreen.Slave
{
    /// <summary>
    /// Slave 节点配置参数
    /// </summary>
    public class ScreenSlaveOptions
    {
        /// <summary>
        /// 网络通信传输模式：Connect 主动连向 Master；Listen 开放本地端口作为正向受控服务 (默认 Connect)
        /// </summary>
        public NetworkTransportMode TransportMode { get; set; } = NetworkTransportMode.Connect;

        /// <summary>
        /// 目标 Master 端主机地址 (IP 或域名，Connect 模式生效)
        /// </summary>
        public string MasterHost { get; set; } = "127.0.0.1";

        /// <summary>
        /// 目标 Master 端监听端口 (Connect 模式生效，默认 9822)
        /// </summary>
        public int MasterPort { get; set; } = 9822;

        /// <summary>
        /// 本地服务端监听主机绑定地址 (Listen 模式生效，默认 0.0.0.0)
        /// </summary>
        public string ListenHost { get; set; } = "0.0.0.0";

        /// <summary>
        /// 本地服务端监听端口 (Listen 模式生效，默认 9822)
        /// </summary>
        public int ListenPort { get; set; } = 9822;

        /// <summary>
        /// 分享模式：ViewOnly (仅观看屏幕) 或 FullControl (完全控制)
        /// </summary>
        public ScreenShareMode ShareMode { get; set; } = ScreenShareMode.FullControl;

        /// <summary>
        /// 初始采集与压缩参数
        /// </summary>
        public CaptureOptionsDto CaptureOptions { get; set; } = new CaptureOptionsDto();

        /// <summary>
        /// Slave 节点展示名称
        /// </summary>
        public string NodeName { get; set; } = string.Empty;

        /// <summary>
        /// 是否开启断线自动重连 (Connect 模式生效，默认 true)
        /// </summary>
        public bool AutoReconnect { get; set; } = true;

        /// <summary>
        /// 重连间隔时间 (毫秒，默认 3000ms)
        /// </summary>
        public int ReconnectIntervalMs { get; set; } = 3000;

        /// <summary>
        /// 是否启用 MixP2P 设备号监听模式（收到同设备号 MQTT 信令传入后立即建链）
        /// </summary>
        public bool UseP2P { get; set; }

        /// <summary>
        /// 本机监听设备号（MixP2P 模式下有效，不含产品前缀；留空则自动读取或生成持久化高熵设备号）
        /// </summary>
        public string? DeviceId { get; set; }

        /// <summary>
        /// 配对接入密码（映射为 MixP2P PreSharedKey；留空或空白字符串表示无密模式）
        /// </summary>
        public string? AccessCode { get; set; }

        /// <summary>
        /// 可选的本地设备身份持久化路径覆盖（一般留空使用默认路径，单元测试可指定临时路径）
        /// </summary>
        public string? IdentityStoragePath { get; set; }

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
