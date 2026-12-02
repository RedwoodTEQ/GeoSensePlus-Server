using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    public class MqttHostedService : IHostedService, IDisposable
    {
        private readonly IMqttService _mqttService;
        private readonly IMqttClientService _mqttClientService;
        private readonly ILogger _logger;

        public MqttHostedService(IMqttService mqttService, IMqttClientService mqttClientService, ILogger<MqttHostedService> logger)
        {
            _mqttService = mqttService;
            _mqttClientService = mqttClientService;
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await _mqttService.StartAsync();

            // The client is not critical for host startup: when the broker (mosquitto)
            // is not reachable the host still starts, it just won't receive messages.
            try
            {
                await _mqttClientService.ConnectAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MQTT client failed to connect, messages will not be received.");
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            // non-clean disconnect; the client wrapper is disposed on shutdown
            (_mqttClientService as IDisposable)?.Dispose();
            await _mqttService.StopAsync();
        }

        public void Dispose()
        {
            Console.WriteLine("MQTT service terminated.");
        }
    }
}
