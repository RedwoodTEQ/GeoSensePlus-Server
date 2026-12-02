using MQTTnet;
using MQTTnet.Formatter;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    public interface IMqttClientService
    {
        Task ConnectAsync();
        Task SubscribeTopic(string topic);
    }

    public class MqttClientService : IMqttClientService, IDisposable
    {
        IMqttClient mqttClient;

        public async Task ConnectAsync()
        {
            // Create a new MQTT client.
            mqttClient = new MqttClientFactory().CreateMqttClient();

            // Create TCP based options using the builder.
            var options = new MqttClientOptionsBuilder().WithClientId("Client1")
                                                        .WithTcpServer("localhost", 1883) // mosquitto from docker compose
                                                        //.WithWebSocketServer("broker.hivemq.com:8000/mqtt")
                                                        //.WithCredentials("bud", "%spencer%")
                                                        //.WithTls()
                                                        //.WithCleanSession()
                                                        .WithProtocolVersion(MqttProtocolVersion.V500)
                                                        .Build();

            // event handlers
            mqttClient.ApplicationMessageReceivedAsync += e =>
            {
                Console.WriteLine("### RECEIVED APPLICATION MESSAGE ###");
                Console.WriteLine($"+ Topic = {e.ApplicationMessage.Topic}");
                Console.WriteLine($"+ Payload = {e.ApplicationMessage.ConvertPayloadToString()}");
                Console.WriteLine($"+ QoS = {e.ApplicationMessage.QualityOfServiceLevel}");
                Console.WriteLine($"+ Retain = {e.ApplicationMessage.Retain}");
                Console.WriteLine();
                return Task.CompletedTask;
            };

            mqttClient.ConnectedAsync += e =>
            {
                Console.WriteLine("### CONNECTED WITH BROKER ###");
                return Task.CompletedTask;
            };

            // Since v5 the client no longer throws when the broker rejects the
            // connection (bad credentials etc.), so the result must be checked.
            var result = await mqttClient.ConnectAsync(options, CancellationToken.None);
            Console.WriteLine($"### CONNECT RESULT: {result.ResultCode} ###");
        }

        public async Task SubscribeTopic(string topic)
        {
            var subscribeOptions = new MqttClientSubscribeOptionsBuilder()
               .WithTopicFilter(topic)
               //.WithAtLeastOnceQoS()
               .Build();

            var subscribeResult = await mqttClient.SubscribeAsync(subscribeOptions, CancellationToken.None);

            Console.WriteLine("### SUBSCRIBED ###");
            Console.WriteLine("### Result: " + subscribeResult.Items.FirstOrDefault()?.ResultCode);
            Console.WriteLine("### Topic: " + subscribeResult.Items.FirstOrDefault()?.TopicFilter?.Topic);
        }

        public void Dispose()
        {
            mqttClient?.Dispose();
        }
    }
}
