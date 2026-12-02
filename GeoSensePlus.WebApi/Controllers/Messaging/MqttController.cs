using GeoSensePlus.Mqtt;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GeoSensePlus.WebApi.Controllers.Messaging;

public record CreateMqttClientRequest(string Host, int Port, string? ClientId = null);
public record MqttBrokerStatus(bool Running, int Port, IReadOnlyList<MqttBrokerClient> Clients);
public record MqttClientConnectionStatus(string ClientId, string Host, int Port, bool Connected);
public record MqttStatusResponse(MqttBrokerStatus Broker, IReadOnlyList<MqttClientConnectionStatus> ClientConnections);

/// <summary>
/// Observes and controls the MQTT runtime: the embedded broker and the outgoing client connections.
/// </summary>
[ApiController]
[Route("api/mqtt")]
public class MqttController : ControllerBase
{
    private readonly IMqttService _mqttService;
    private readonly IMqttClientService _mqttClients;

    public MqttController(IMqttService mqttService, IMqttClientService mqttClients)
    {
        _mqttService = mqttService;
        _mqttClients = mqttClients;
    }

    /// <summary>
    /// Returns the status of the embedded broker (running state and connected clients)
    /// and of all outgoing client connections. The embedded connection is working when
    /// Broker.Running is true and the client connection on the broker port reports
    /// Connected = true.
    /// </summary>
    [HttpGet("status")]
    public async Task<ActionResult<MqttStatusResponse>> GetStatus()
    {
        var brokerClients = await _mqttService.GetClientsAsync();
        var broker = new MqttBrokerStatus(_mqttService.IsStarted, _mqttService.Port, brokerClients);
        var connections = _mqttClients.Connections
            .Select(ToStatus)
            .ToList();
        return Ok(new MqttStatusResponse(broker, connections));
    }

    /// <summary>
    /// Starts the embedded MQTT broker. No-op when already running.
    /// </summary>
    [HttpPost("broker/start")]
    public async Task<IActionResult> StartBroker()
    {
        await _mqttService.StartAsync();
        return Ok(new { running = _mqttService.IsStarted });
    }

    /// <summary>
    /// Stops the embedded MQTT broker. Existing client connections are not
    /// touched; the ones pointing at this broker will report Connected = false.
    /// No-op when not running.
    /// </summary>
    [HttpPost("broker/stop")]
    public async Task<IActionResult> StopBroker()
    {
        await _mqttService.StopAsync();
        return Ok(new { running = _mqttService.IsStarted });
    }

    /// <summary>
    /// Connects a new MQTT client to the given broker, e.g. to retry mosquitto
    /// after it has come up. The client id is generated when omitted.
    /// </summary>
    [HttpPost("clients")]
    public async Task<ActionResult<MqttClientConnectionStatus>> CreateClient([FromBody] CreateMqttClientRequest request)
    {
        MqttClientConnection connection;
        try
        {
            connection = await _mqttClients.ConnectAsync(request.Host, request.Port, request.ClientId);
        }
        catch (Exception ex) // broker unreachable etc.
        {
            return BadRequest(ex.Message);
        }
        return Created($"api/mqtt/clients/{connection.ClientId}", ToStatus(connection));
    }

    /// <summary>
    /// Cleanly disconnects the client connection with the given client id.
    /// </summary>
    [HttpDelete("clients/{clientId}")]
    public async Task<IActionResult> RemoveClient(string clientId)
    {
        var removed = await _mqttClients.DisconnectAsync(clientId);
        return removed ? Ok() : NotFound();
    }

    private static MqttClientConnectionStatus ToStatus(MqttClientConnection connection)
    {
        return new MqttClientConnectionStatus(connection.ClientId, connection.Host, connection.Port, connection.IsConnected);
    }
}
