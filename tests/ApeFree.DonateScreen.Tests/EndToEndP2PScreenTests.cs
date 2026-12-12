using ApeFree.DonateScreen.Contracts;
using ApeFree.DonateScreen.Master;
using ApeFree.DonateScreen.Slave;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MQTTnet;
using MQTTnet.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ApeFree.DonateScreen.Tests
{
    [TestClass]
    [DoNotParallelize]
    public class EndToEndP2PScreenTests
    {
        private static int GetAvailablePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static async Task<(MqttServer Server, int Port)> StartEmbeddedBrokerAsync()
        {
            int port = GetAvailablePort();
            var mqttFactory = new MqttFactory();
            var options = new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointPort(port)
                .Build();
            var server = mqttFactory.CreateMqttServer(options);
            await server.StartAsync();
            return (server, port);
        }

        [TestMethod]
        public async Task MixP2P_MasterConnectsToSlave_ShouldExchangeTopologyFramesAndDisconnectCleanly()
        {
            var (broker, port) = await StartEmbeddedBrokerAsync();
            string tempIdentity = Path.Combine(Path.GetTempPath(), $"ds-e2e-id-{Guid.NewGuid():N}.json");
            try
            {
                string slaveId = "scrslave-" + Guid.NewGuid().ToString("N")[..6];
                const string accessCode = "scrpass123";

                var slaveOpts = new ScreenSlaveOptions
                {
                    UseP2P = true,
                    DeviceId = slaveId,
                    AccessCode = accessCode,
                    IdentityStoragePath = tempIdentity,
                    MqttHost = "127.0.0.1",
                    MqttPort = port,
                    StunServers = new List<string>(),
                    AutoReconnect = false,
                    ShareMode = ScreenShareMode.FullControl,
                    CaptureOptions = new CaptureOptionsDto { MaxFps = 10 }
                };
                using var slaveNode = new ScreenSlaveNode(slaveOpts);
                await slaveNode.StartAsync();

                Assert.IsTrue(slaveNode.IsP2PListening);
                Assert.AreEqual(slaveId, slaveNode.LocalDeviceId);
                Assert.AreEqual(accessCode, slaveNode.EffectiveAccessCode);

                var masterOpts = new ScreenMasterOptions
                {
                    UseP2P = true,
                    DeviceId = "scrmaster-" + Guid.NewGuid().ToString("N")[..6],
                    TargetDeviceId = null,
                    AccessCode = accessCode,
                    MqttHost = "127.0.0.1",
                    MqttPort = port,
                    StunServers = new List<string>(),
                    AutoReconnect = false
                };
                using var masterNode = new ScreenMasterNode(masterOpts);
                var disconnectedTcs = new TaskCompletionSource<SlaveSession>(TaskCreationOptions.RunContinuationsAsynchronously);
                masterNode.SessionManager.SlaveDisconnected += (_, s) => disconnectedTcs.TrySetResult(s);

                await masterNode.StartAsync();
                Assert.IsTrue(masterNode.IsRunning);

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                SlaveSession? session = await masterNode.ConnectToP2PSlaveAsync(slaveNode.LocalDeviceId!, accessCode, null, cts.Token);
                Assert.IsNotNull(session);
                Assert.AreEqual(slaveNode.LocalDeviceId, session.Info.LocalDeviceId);
                Assert.IsNotNull(session.ScreenService);
                Assert.IsNotNull(session.InputService);

                ScreenTopologyDto topo = session.ScreenService.GetScreenTopology();
                Assert.IsNotNull(topo);
                Assert.IsTrue(topo.Width > 0 && topo.Height > 0, "Expected non-zero display dimensions.");

                var frameTcs = new TaskCompletionSource<ScreenFramePacketDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.FrameReceived += (_, pkt) => frameTcs.TrySetResult(pkt);
                session.ScreenService.SetRefreshQuota(3);

                ScreenFramePacketDto frame = await frameTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsNotNull(frame);
                Assert.IsTrue(frame.DisplayWidth > 0 && frame.DisplayHeight > 0);

                session.InputService.ResetInputState();

                await slaveNode.StopAsync();
                SlaveSession removed = await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.AreEqual(session.Info.SlaveId, removed.Info.SlaveId);
                Assert.IsNull(masterNode.SessionManager.GetSession(session.Info.SlaveId));

                await masterNode.StopAsync();
            }
            finally
            {
                await broker.StopAsync();
                broker.Dispose();
                if (File.Exists(tempIdentity))
                {
                    File.Delete(tempIdentity);
                }
            }
        }

        [TestMethod]
        public async Task MixP2P_WrongAccessCode_ShouldRejectConnection()
        {
            var (broker, port) = await StartEmbeddedBrokerAsync();
            string tempIdentity = Path.Combine(Path.GetTempPath(), $"ds-e2e-auth-{Guid.NewGuid():N}.json");
            try
            {
                string slaveId = "scrauth-" + Guid.NewGuid().ToString("N")[..6];
                var slaveOpts = new ScreenSlaveOptions
                {
                    UseP2P = true,
                    DeviceId = slaveId,
                    AccessCode = "right-secret",
                    IdentityStoragePath = tempIdentity,
                    MqttHost = "127.0.0.1",
                    MqttPort = port,
                    StunServers = new List<string>(),
                    AutoReconnect = false
                };
                using var slaveNode = new ScreenSlaveNode(slaveOpts);
                await slaveNode.StartAsync();

                var masterOpts = new ScreenMasterOptions
                {
                    UseP2P = true,
                    DeviceId = "scrmaster-bad-" + Guid.NewGuid().ToString("N")[..4],
                    MqttHost = "127.0.0.1",
                    MqttPort = port,
                    StunServers = new List<string>(),
                    AutoReconnect = false
                };
                using var masterNode = new ScreenMasterNode(masterOpts);
                await masterNode.StartAsync();

                bool rejected = false;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    SlaveSession? session = await masterNode.ConnectToP2PSlaveAsync(slaveId, "wrong-secret", null, cts.Token);
                    rejected = session == null;
                }
                catch (Exception)
                {
                    rejected = true;
                }

                Assert.IsTrue(rejected, "Connection with mismatched AccessCode must be rejected.");
                Assert.AreEqual(0, slaveNode.ConnectedMasterCount);

                await masterNode.StopAsync();
                await slaveNode.StopAsync();
            }
            finally
            {
                await broker.StopAsync();
                broker.Dispose();
                if (File.Exists(tempIdentity))
                {
                    File.Delete(tempIdentity);
                }
            }
        }
    }
}
