using ApeFree.ApeRpc.BytesIO;
using ApeFree.DonateScreen.Contracts;
using ApeFree.DonateScreen.Master;
using ApeFree.DonateScreen.Slave;
using ApeFree.MixP2P.BytesIO;
using ApeFree.MixP2P.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace ApeFree.DonateScreen.Tests
{
    [TestClass]
    public class P2PUnitTests
    {
        [TestMethod]
        public void DeviceIdentity_PrefixScoping_ShouldIsolateDonateScreenTopics()
        {
            Assert.AreEqual("ds", DeviceIdentityHelper.ProductPrefixes.DonateScreen);

            string scoped = DeviceIdentityHelper.FormatScopedTerminalId(
                DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                "screen-node-01");
            Assert.AreEqual("ds.screen-node-01", scoped);

            string stripped = DeviceIdentityHelper.StripProductPrefix(
                DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                scoped);
            Assert.AreEqual("screen-node-01", stripped);

            string foreign = DeviceIdentityHelper.StripProductPrefix(
                DeviceIdentityHelper.ProductPrefixes.DonateScreen,
                "dp.screen-node-01");
            Assert.AreEqual("dp.screen-node-01", foreign);
        }

        [TestMethod]
        public void DeviceIdentity_Persistence_ShouldPreservePasswordlessMode()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"ds-id-{Guid.NewGuid():N}.json");
            try
            {
                var saved = new DeviceIdentityRecord
                {
                    DeviceId = "scr-dev-1234",
                    AccessCode = string.Empty
                };
                DeviceIdentityHelper.Save("DonateScreen", saved, tempFile);

                var loaded = DeviceIdentityHelper.LoadOrCreate("DonateScreen", tempFile);
                Assert.AreEqual("scr-dev-1234", loaded.DeviceId);
                Assert.AreEqual(string.Empty, loaded.AccessCode);
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }

        [TestMethod]
        public void MixP2PByteRpcDefaults_CreateOptions_ShouldEnforceLosslessQueueAnd64MbLimit()
        {
            MixP2POptions secured = MixP2PByteRpcDefaults.CreateOptions(
                mqttHost: "127.0.0.1",
                mqttPort: 1883,
                useTls: false,
                mqttUsername: null,
                mqttPassword: null,
                accessCode: "sec-code-88",
                dangerousAcceptAnyServerCertificate: false,
                serverCertificateName: null,
                stunServers: Array.Empty<string>(),
                turnServers: null);

            Assert.AreEqual(64 * 1024 * 1024, secured.MaxMessageSize);
            Assert.IsTrue(secured.MaxPendingQueueBytes >= 64L * 1024 * 1024);
            Assert.AreEqual(192 * 1024, secured.MaxMessageChunkSize);
            Assert.AreEqual(4 * 1024 * 1024, secured.MaxBufferedAmount);
            Assert.IsFalse(secured.DropOldestWhenQueueFull);
            Assert.IsFalse(secured.EnableAutoReconnect);
            Assert.AreEqual("sec-code-88", secured.Security.PreSharedKey);
            Assert.IsTrue(secured.Security.RejectUnauthenticatedSignaling);
            var unpacker = new BytesRpcUnpacker();
            Assert.AreEqual(64 * 1024 * 1024, unpacker.MaxBufferSize);
            Assert.AreEqual(BytesRpcProtocol.MaxPacketLength, unpacker.MaxBufferSize);

            MixP2POptions passwordless = MixP2PByteRpcDefaults.CreateOptions(
                mqttHost: "127.0.0.1",
                mqttPort: 1883,
                useTls: false,
                mqttUsername: null,
                mqttPassword: null,
                accessCode: string.Empty,
                dangerousAcceptAnyServerCertificate: false,
                serverCertificateName: null,
                stunServers: Array.Empty<string>(),
                turnServers: null);

            Assert.IsNull(passwordless.Security.PreSharedKey);
            Assert.IsFalse(passwordless.Security.RejectUnauthenticatedSignaling);
        }

        [TestMethod]
        public void MixP2PByteRpcDefaults_TryParseTurnServer_ShouldParseValidAndRejectInvalid()
        {
            Assert.IsTrue(MixP2PByteRpcDefaults.TryParseTurnServer(
                "turn:turn.example.com:3478|alice|secret",
                out TurnServerConfig? config));
            Assert.IsNotNull(config);
            Assert.AreEqual("turn:turn.example.com:3478", config.Uri);
            Assert.AreEqual("alice", config.Username);
            Assert.AreEqual("secret", config.Password);

            Assert.IsFalse(MixP2PByteRpcDefaults.TryParseTurnServer(string.Empty, out _));
            Assert.IsFalse(MixP2PByteRpcDefaults.TryParseTurnServer("   ", out _));
            Assert.IsFalse(MixP2PByteRpcDefaults.TryParseTurnServer("|alice|secret", out _));
        }

        [TestMethod]
        public void ScreenOptions_Defaults_ShouldInitializeMixP2PProperties()
        {
            var master = new ScreenMasterOptions();
            Assert.IsFalse(master.UseP2P);
            Assert.AreEqual(NetworkTransportMode.Listen, master.TransportMode);
            Assert.IsFalse(string.IsNullOrWhiteSpace(master.MqttHost));
            Assert.IsTrue(master.MqttPort > 0);
            Assert.IsNotNull(master.TurnServers);

            var slave = new ScreenSlaveOptions();
            Assert.IsFalse(slave.UseP2P);
            Assert.AreEqual(NetworkTransportMode.Connect, slave.TransportMode);
            Assert.IsFalse(string.IsNullOrWhiteSpace(slave.MqttHost));
            Assert.IsTrue(slave.MqttPort > 0);
            Assert.IsNotNull(slave.TurnServers);
        }
    }
}
