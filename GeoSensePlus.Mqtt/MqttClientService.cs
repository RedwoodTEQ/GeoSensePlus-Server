using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GeoSensePlus.Mqtt
{
    /// <summary>
    /// Manages the lifetime of multiple simultaneous MQTT client connections.
    /// </summary>
    public interface IMqttClientService
    {
        /// <summary>
        /// Connects to a broker and returns the live connection.
        /// When <paramref name="clientId"/> is omitted a unique one is generated
        /// (client ids must be unique per broker, duplicates kick the older session).
        /// </summary>
        Task<MqttClientConnection> ConnectAsync(string host, int port, string clientId = null);

        /// <summary>
        /// Cleanly disconnects and disposes every live connection.
        /// </summary>
        Task DisconnectAllAsync();

        /// <summary>
        /// Cleanly disconnects the connection with the given client id.
        /// Returns false when no such live connection exists.
        /// </summary>
        Task<bool> DisconnectAsync(string clientId);

        /// <summary>
        /// The currently live connections.
        /// </summary>
        IReadOnlyCollection<MqttClientConnection> Connections { get; }
    }

    public class MqttClientService : IMqttClientService
    {
        // keyed by client id; each connection deregisters itself when it closes
        private readonly ConcurrentDictionary<string, MqttClientConnection> connections = new ConcurrentDictionary<string, MqttClientConnection>();

        public IReadOnlyCollection<MqttClientConnection> Connections => connections.Values.ToArray();

        public async Task<MqttClientConnection> ConnectAsync(string host, int port, string clientId = null)
        {
            if (clientId == null)
            {
                clientId = $"client_{Guid.NewGuid():N}";
            }

            var connection = new MqttClientConnection(host, port, clientId, c => connections.TryRemove(c.ClientId, out _));

            // register before connecting so shutdown cannot miss a connecting client;
            // deregister again when the connection fails
            connections[clientId] = connection;
            try
            {
                await connection.ConnectAsync();
                return connection;
            }
            catch
            {
                connections.TryRemove(clientId, out _);
                connection.Dispose();
                throw;
            }
        }

        public async Task DisconnectAllAsync()
        {
            foreach (var connection in connections.Values.ToArray())
            {
                await connection.DisconnectAsync();
            }
        }

        public async Task<bool> DisconnectAsync(string clientId)
        {
            // remove first so the connection's own deregister callback is a no-op
            if (connections.TryRemove(clientId, out var connection))
            {
                await connection.DisconnectAsync();
                return true;
            }
            return false;
        }
    }
}
