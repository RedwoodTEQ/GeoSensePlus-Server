using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    public static class MqttServiceExt
    {
        public static void AddMqtt(this IServiceCollection services)
        {
            services.AddSingleton<IMqttBrokerService, MqttBrokerService>();
            // Singleton on purpose: MqttHostedService connects the client when the host
            // starts, and all consumers must share that connected instance.
            services.AddSingleton<IMqttClientService, MqttClientService>();
            services.AddHostedService<MqttHostedService>();
        }
    }
}
