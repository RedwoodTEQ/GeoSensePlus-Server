using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    /// <summary>
    /// A client currently connected to the embedded broker.
    /// </summary>
    public record MqttBrokerClient(string ClientId, string Endpoint, DateTime ConnectedAt);

    public interface IMqttBrokerService
    {
        int Port { get; }
        bool IsStarted { get; }
        Task StartAsync();
        Task StopAsync();
        Task PublishAsync(string topic, string message);
        Task<IReadOnlyList<MqttBrokerClient>> GetClientsAsync();
    }

    public class MqttBrokerService : IMqttBrokerService
    {
        private const int _port = 11883;
        private MqttServer _mqttServer;
        private readonly ILogger _logger;

        public MqttBrokerService(ILogger<MqttBrokerService> logger)
        {
            _logger = logger;
        }

        public int Port => _port;

        public bool IsStarted => _mqttServer?.IsStarted ?? false;

        private void InitEventHandlers(MqttServer svr)
        {
            svr.InterceptingPublishAsync += e => {
                var clientId = e.ClientId;
                var topic = e.ApplicationMessage.Topic;
                var payload = e.ApplicationMessage.ConvertPayloadToString();
                _logger.LogInformation($"MQTT client [{clientId}] published to topic [{topic}] with payload: [{payload}]");
                return Task.CompletedTask;
            };

            svr.ClientConnectedAsync += e => {
                _logger.LogInformation(e.ClientId + " Connected.");
                return Task.CompletedTask;
            };

            svr.ClientDisconnectedAsync += e=> {
                _logger.LogInformation(e.ClientId + " Disconnected.");
                return Task.CompletedTask;
            };

            svr.ClientSubscribedTopicAsync += e => {
                // Since v5 TopicFilter is an MqttTopicFilter object instead of a raw string
                _logger.LogInformation(e.ClientId + " subscribed to " + e.TopicFilter.Topic);
                return Task.CompletedTask;
            };

            svr.ClientUnsubscribedTopicAsync += e => {
                _logger.LogInformation(e.ClientId + " unsubscribed to " + e.TopicFilter);
                return Task.CompletedTask;
            };
        }

        public Task StartAsync()
        {
            // start is idempotent: re-binding the port while already listening would fail
            if (IsStarted)
            {
                return Task.CompletedTask;
            }

            // The port for the default endpoint is 1883.
            // The default endpoint is NOT encrypted!
            var optionsBuilder = new MqttServerOptionsBuilder()
                .WithConnectionBacklog(1000)
                .WithDefaultEndpoint()
                .WithDefaultEndpointPort(_port)
                .Build();


            _mqttServer = new MqttServerFactory().CreateMqttServer(optionsBuilder);
            InitEventHandlers(_mqttServer);

            Console.WriteLine($"MQTT service (over TCP) listening on port {_port}");
            return _mqttServer.StartAsync();
        }

        public async Task StopAsync()
        {
            // stop is idempotent: stopping/disposing twice would throw
            if (!IsStarted)
            {
                return;
            }

            await _mqttServer.StopAsync();
            _mqttServer.Dispose();
            _mqttServer = null;
        }

        public async Task<IReadOnlyList<MqttBrokerClient>> GetClientsAsync()
        {
            if (!IsStarted)
            {
                return Array.Empty<MqttBrokerClient>();
            }

            var clients = await _mqttServer.GetClientsAsync();
            return clients.Select(c => new MqttBrokerClient(c.Id, c.RemoteEndPoint?.ToString() ?? "", c.ConnectedTimestamp))
                          .ToList();
        }

        public async Task PublishAsync(string topic, string message)
        {
            var mqttMsg = new MqttApplicationMessageBuilder().WithTopic(topic)
                                                             .WithPayload(message)
                                                             .Build();
            // send message
            await _mqttServer.InjectApplicationMessage(
                new InjectedMqttApplicationMessage(mqttMsg)
                {
                    SenderClientId = "server"
                });
        }
    }
}
