using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    public class MqttHostedService : IHostedService, IDisposable
    {
        private readonly IMqttBrokerService _mqttBrokerService;
        private readonly IMqttClientService _mqttClientService;
        private readonly ILogger _logger;

        public MqttHostedService(IMqttBrokerService mqttBrokerService, IMqttClientService mqttClientService, ILogger<MqttHostedService> logger)
        {
            _mqttBrokerService = mqttBrokerService;
            _mqttClientService = mqttClientService;
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await _mqttBrokerService.StartAsync();

            await ConnectStartupClient("localhost", 11883);     // embedded broker
            await ConnectStartupClient("localhost", 1883);      // mosquitto from docker compose
        }

        private async Task ConnectStartupClient(string host, int port)
        {
            try
            {
                await _mqttClientService.ConnectAsync(host, port);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"MQTT client failed to connect to {host}:{port}, no messages will be received from it.");
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            await _mqttClientService.DisconnectAllAsync();
            await _mqttBrokerService.StopAsync();
        }

        public void Dispose()
        {
            Console.WriteLine("MQTT service terminated.");
        }
    }
}
