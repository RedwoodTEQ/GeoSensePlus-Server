using GeoSensePlus.Mqtt;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace GeoSensePlus.WebApi.Controllers.Messaging;

public record CreateOutboundClientRequest(string Host, int Port, string? ClientId = null);

/// <summary>
/// A client currently connected to the embedded broker (an incoming client owned
/// by whoever connected, not by this service).
/// </summary>
public record MqttBrokerClientStatus(string ClientId, string Endpoint, DateTime ConnectedAt);

/// <summary>
/// A client connection created by this service, pointing at a broker
/// (the embedded one or an external one such as mosquitto).
/// </summary>
public record MqttOutboundClientStatus(string ClientId, string Host, int Port, bool Connected);

public record MqttBrokerStatus(bool Running, int Port, IReadOnlyList<MqttBrokerClientStatus> BrokerClients);
public record MqttStatusResponse(MqttBrokerStatus Broker, IReadOnlyList<MqttOutboundClientStatus> OutboundClients);

/// <summary>
/// Observes and controls the MQTT runtime: the embedded broker (with its incoming
/// broker clients) and the outbound clients this service connects to external brokers.
/// </summary>
[ApiController]
[Route("api/mqtt")]
public class MqttController : ControllerBase
{
    private readonly IMqttBrokerService _mqttBrokerService;
    private readonly IMqttClientService _mqttClients;

    public MqttController(IMqttBrokerService mqttBrokerService, IMqttClientService mqttClients)
    {
        _mqttBrokerService = mqttBrokerService;
        _mqttClients = mqttClients;
    }

    /// <summary>
    /// Returns the status of the embedded broker (running state and its incoming
    /// broker clients) and of all outbound clients this service has connected.
    /// The embedded connection is working when Broker.Running is true and the
    /// outbound client on the broker port reports Connected = true.
    /// </summary>
    [HttpGet("status")]
    public async Task<ActionResult<MqttStatusResponse>> GetStatus()
    {
        var brokerClients = (await _mqttBrokerService.GetClientsAsync()).Select(ToStatus).ToList();
        var outboundClients = _mqttClients.Connections.Select(ToOutboundStatus).ToList();
        return Ok(new MqttStatusResponse(
            new MqttBrokerStatus(_mqttBrokerService.IsStarted, _mqttBrokerService.Port, brokerClients),
            outboundClients));
    }

    /// <summary>
    /// Lists the clients currently connected to the embedded broker.
    /// </summary>
    [HttpGet("broker/clients")]
    public async Task<ActionResult<IReadOnlyList<MqttBrokerClientStatus>>> GetBrokerClients()
    {
        var brokerClients = await _mqttBrokerService.GetClientsAsync();
        return Ok(brokerClients.Select(ToStatus).ToList());
    }

    /// <summary>
    /// Starts the embedded MQTT broker. No-op when already running.
    /// </summary>
    [HttpPost("broker/start")]
    public async Task<IActionResult> StartBroker()
    {
        await _mqttBrokerService.StartAsync();
        return Ok(new { running = _mqttBrokerService.IsStarted });
    }

    /// <summary>
    /// Stops the embedded MQTT broker. Outbound clients are not touched; the one
    /// pointing at this broker will report Connected = false. No-op when not running.
    /// </summary>
    [HttpPost("broker/stop")]
    public async Task<IActionResult> StopBroker()
    {
        await _mqttBrokerService.StopAsync();
        return Ok(new { running = _mqttBrokerService.IsStarted });
    }

    /// <summary>
    /// Lists the outbound clients this service has connected to brokers
    /// (the embedded one and external ones such as mosquitto).
    /// </summary>
    [HttpGet("outbound-clients")]
    public ActionResult<IReadOnlyList<MqttOutboundClientStatus>> GetOutboundClients()
    {
        return Ok(_mqttClients.Connections.Select(ToOutboundStatus).ToList());
    }

    /// <summary>
    /// Connects a new outbound client to the given broker, e.g. to retry mosquitto
    /// after it has come up. The client id is generated when omitted.
    /// </summary>
    [HttpPost("outbound-clients")]
    public async Task<ActionResult<MqttOutboundClientStatus>> CreateOutboundClient([FromBody] CreateOutboundClientRequest request)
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
        return Created($"api/mqtt/outbound-clients/{connection.ClientId}", ToOutboundStatus(connection));
    }

    /// <summary>
    /// Cleanly disconnects the outbound client with the given client id.
    /// </summary>
    [HttpDelete("outbound-clients/{clientId}")]
    public async Task<IActionResult> RemoveOutboundClient(string clientId)
    {
        var removed = await _mqttClients.DisconnectAsync(clientId);
        return removed ? Ok() : NotFound();
    }

    private static MqttBrokerClientStatus ToStatus(MqttBrokerClient brokerClient)
    {
        return new MqttBrokerClientStatus(brokerClient.ClientId, brokerClient.Endpoint, brokerClient.ConnectedAt);
    }

    private static MqttOutboundClientStatus ToOutboundStatus(MqttClientConnection connection)
    {
        return new MqttOutboundClientStatus(connection.ClientId, connection.Host, connection.Port, connection.IsConnected);
    }
}
