using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    /// <summary>
    /// A single live MQTT connection to one broker. Instances are created and tracked by
    /// <see cref="IMqttClientService"/>; use <see cref="SubscribeTopic"/> to receive messages.
    /// </summary>
    public class MqttClientConnection : IDisposable
    {
        private readonly IMqttClient mqttClient;
        private readonly MqttClientOptions options;
        private readonly Action<MqttClientConnection> onClosed;
        private bool closed;

        public string Host { get; }
        public int Port { get; }
        public string ClientId { get; }

        internal MqttClientConnection(string host, int port, string clientId, Action<MqttClientConnection> onClosed)
        {
            Host = host;
            Port = port;
            ClientId = clientId;
            this.onClosed = onClosed;

            // Create TCP based options using the builder.
            options = new MqttClientOptionsBuilder().WithClientId(clientId)
                                                    .WithTcpServer(host, port)
                                                    //.WithWebSocketServer("broker.hivemq.com:8000/mqtt")
                                                    //.WithCredentials("bud", "%spencer%")
                                                    //.WithTls()
                                                    //.WithCleanSession()
                                                    .WithProtocolVersion(MqttProtocolVersion.V500)
                                                    .Build();

            // Create a new MQTT client.
            mqttClient = new MqttClientFactory().CreateMqttClient();

            // When the connection is dropped by the broker or the network,
            // mark closed and deregister from the manager. Local closes
            // (DisconnectAsync/Dispose) set the flag first and deregister
            // themselves, so this never fires twice.
            mqttClient.DisconnectedAsync += e =>
            {
                if (!closed)
                {
                    closed = true;
                    onClosed?.Invoke(this);
                    // dispose off the event thread; disposing from inside the
                    // handler can deadlock the client's processing loop
                    _ = Task.Run(() => mqttClient.Dispose());
                }
                return Task.CompletedTask;
            };
        }

        /// <summary>
        /// Whether the underlying MQTT connection is currently established.
        /// </summary>
        public bool IsConnected => mqttClient.IsConnected;

        public async Task ConnectAsync()
        {
            // event handlers
            mqttClient.ApplicationMessageReceivedAsync += e =>
            {
                Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] RECEIVED APPLICATION MESSAGE ###");
                Console.WriteLine($"+ Topic = {e.ApplicationMessage.Topic}");
                Console.WriteLine($"+ Payload = {e.ApplicationMessage.ConvertPayloadToString()}");
                Console.WriteLine($"+ QoS = {e.ApplicationMessage.QualityOfServiceLevel}");
                Console.WriteLine($"+ Retain = {e.ApplicationMessage.Retain}");
                Console.WriteLine();
                return Task.CompletedTask;
            };

            mqttClient.ConnectedAsync += e =>
            {
                Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] CONNECTED WITH BROKER ###");
                return Task.CompletedTask;
            };

            // Since v5 the client no longer throws when the broker rejects the
            // connection (bad credentials etc.), so the result must be checked.
            var result = await mqttClient.ConnectAsync(options, CancellationToken.None);
            Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] CONNECT RESULT: {result.ResultCode} ###");
        }

        public async Task SubscribeTopic(string topic)
        {
            var subscribeOptions = new MqttClientSubscribeOptionsBuilder()
               .WithTopicFilter(topic)
               //.WithAtLeastOnceQoS()
               .Build();

            var subscribeResult = await mqttClient.SubscribeAsync(subscribeOptions, CancellationToken.None);

            Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] SUBSCRIBED ###");
            Console.WriteLine("### Result: " + subscribeResult.Items.FirstOrDefault()?.ResultCode);
            Console.WriteLine("### Topic: " + subscribeResult.Items.FirstOrDefault()?.TopicFilter?.Topic);
        }

        /// <summary>
        /// Clean disconnect: sends a MQTT DISCONNECT packet before closing the connection,
        /// then deregisters from the owning <see cref="IMqttClientService"/>.
        /// </summary>
        public async Task DisconnectAsync()
        {
            if (closed) return;
            closed = true;

            await mqttClient.DisconnectAsync(MqttClientDisconnectOptionsReason.NormalDisconnection);
            mqttClient.Dispose();
            onClosed?.Invoke(this);
        }

        /// <summary>
        /// Non-clean disconnect (no DISCONNECT packet sent), then deregisters from the
        /// owning <see cref="IMqttClientService"/>.
        /// </summary>
        public void Dispose()
        {
            if (closed) return;
            closed = true;

            mqttClient.Dispose();
            onClosed?.Invoke(this);
        }
    }
}
