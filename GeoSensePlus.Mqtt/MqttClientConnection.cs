using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    /// <summary>
    /// A message received on an outbound client connection.
    /// </summary>
    public record MqttReceivedMessage(string Topic, string Payload);

    /// <summary>
    /// A single live MQTT connection to one broker. Instances are created and tracked by
    /// <see cref="IMqttClientService"/>; use <see cref="SubscribeTopic(string, Func{MqttReceivedMessage, Task})"/>
    /// to receive messages.
    /// </summary>
    public class MqttClientConnection : IDisposable
    {
        private readonly IMqttClient mqttClient;
        private readonly MqttClientOptions options;
        private readonly Action<MqttClientConnection> onClosed;
        private bool closed;

        // topic filter -> handler; each topic filter has one handler on a connection
        private readonly ConcurrentDictionary<string, Func<MqttReceivedMessage, Task>> handlers = new ConcurrentDictionary<string, Func<MqttReceivedMessage, Task>>();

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
            mqttClient.ApplicationMessageReceivedAsync += async e =>
            {
                Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] RECEIVED APPLICATION MESSAGE ###");
                Console.WriteLine($"+ Topic = {e.ApplicationMessage.Topic}");
                Console.WriteLine($"+ Payload = {e.ApplicationMessage.ConvertPayloadToString()}");
                Console.WriteLine($"+ QoS = {e.ApplicationMessage.QualityOfServiceLevel}");
                Console.WriteLine($"+ Retain = {e.ApplicationMessage.Retain}");
                Console.WriteLine();

                await DispatchAsync(new MqttReceivedMessage(e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString()));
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

        /// <summary>
        /// Subscribes the topic filter without handling its messages; they are only printed.
        /// </summary>
        public Task SubscribeTopic(string topic)
        {
            return SubscribeAsync(topic);
        }

        /// <summary>
        /// Subscribes the topic filter and routes every message whose topic matches it to <paramref name="handler"/>.
        /// Each topic filter has one handler on a connection: subscribing a topic filter again only replaces its handler.
        /// </summary>
        /// <remarks>
        /// The handler runs on the receive loop of this connection, it should return promptly. An exception
        /// it throws is printed and doesn't affect other handlers nor the connection.
        /// </remarks>
        public async Task SubscribeTopic(string topic, Func<MqttReceivedMessage, Task> handler)
        {
            if (!handlers.TryAdd(topic, handler))
            {
                handlers[topic] = handler;
                return;
            }

            try
            {
                await SubscribeAsync(topic);
            }
            catch
            {
                // not subscribed at the broker, so don't keep a handler for it
                handlers.TryRemove(topic, out _);
                throw;
            }
        }

        private async Task DispatchAsync(MqttReceivedMessage message)
        {
            // snapshot of the handlers, so a handler subscribed meanwhile is neither missed nor invoked twice
            var matchingHandlers = handlers
                .Where(h => MqttTopicMatcher.IsMatch(message.Topic, h.Key))
                .Select(h => h.Value)
                .ToArray();

            foreach (var handler in matchingHandlers)
            {
                try
                {
                    await handler(message);
                }
                catch (Exception ex)
                {
                    // a consumer must not be able to break the receive loop of this connection
                    Console.WriteLine($"### [{ClientId} @ {Host}:{Port}] HANDLER ERROR on topic {message.Topic} ###");
                    Console.WriteLine(ex);
                }
            }
        }

        private async Task SubscribeAsync(string topic)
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
