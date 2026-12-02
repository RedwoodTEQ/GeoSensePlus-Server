# GeoSensePlus.Mqtt

MQTT integration library for GeoSense+. Built on [MQTTnet](https://github.com/dotnet/MQTTnet) **5.2.0** (client from the `MQTTnet` package, embedded broker from the `MQTTnet.Server` package), speaking MQTT protocol v5.0.

The library provides two independent pieces:

| Service | What it is | Where it connects |
|---|---|---|
| `IMqttService` | An embedded MQTT broker (MQTTnet server) that the app hosts in-process | Listens on TCP **11883** |
| `IMqttClientService` | A connection manager for multiple simultaneous MQTT clients | Creates connections to any broker on demand |

```
                     ┌─────────────────────────────┐
 GeoSensePlus.WebApi │  IMqttService (embedded     │  listens :11883
 (hosts the broker)  │  MQTTnet broker)            │◄── MQTT clients (incl. one from IMqttClientService)
                     └─────────────────────────────┘
                     ┌─────────────────────────────┐
 any app part        │  IMqttClientService         │  manages MqttClientConnection instances:
 needing to consume  │  (connection manager)       │  startup: :11883 (embedded) + :1883 (mosquitto),
                     └─────────────────────────────┘  more on demand via ConnectAsync(host, port)
```

## Registration

### In a web host (GeoSensePlus.WebApi)

One call in `Startup.ConfigureServices`:

```csharp
services.AddMqtt();
```

This registers:

- `IMqttService` → `MqttService` as a **singleton** — the embedded broker
- `IMqttClientService` → `MqttClientService` as a **singleton** — the connection manager
- `MqttHostedService` — an `IHostedService` that starts/stops the embedded broker and connects/disconnects the client connections together with the host

### In the CLI (no generic host)

`GeoSensePlus.Cli` registers the services directly, without the hosted service, so the broker must be started manually (see `mqtt server` below):

```csharp
services.AddTransient<IMqttService, MqttService>();
services.AddSingleton<IMqttClientService, MqttClientService>();
```

## Using the embedded broker (`IMqttService`)

The broker starts automatically with the host (via `MqttHostedService`) and logs all broker activity through `ILogger`: client connect/disconnect, topic subscribe/unsubscribe, and every published message (client id, topic, payload).

Publishing a message to all subscribers of a topic (the message is injected directly at the broker, no connecting client needed):

```csharp
public class MessageController : ControllerBase
{
    private readonly IMqttService _mqttSvc;

    public MessageController(IMqttService mqttSvc)
    {
        _mqttSvc = mqttSvc;
    }

    [HttpPost]
    public async Task<IActionResult> Post([FromBody] object data)
    {
        await _mqttSvc.PublishAsync("RawMessage", data.ToString());
        return Ok();
    }
}
```

API surface:

```csharp
public interface IMqttService
{
    int Port { get; }                          // 11883
    Task StartAsync();                         // start listening on the configured port
    Task StopAsync();                          // stop and dispose the broker
    Task PublishAsync(string topic, string message);  // inject a message at the broker
}
```

## Using the clients (`IMqttClientService`)

`IMqttClientService` manages the lifetime of multiple simultaneous MQTT connections. Each connection is a `MqttClientConnection` wrapping exactly one MQTTnet client with its own client id, subscriptions and received-message handler.

```csharp
public class MyConsumer
{
    private readonly IMqttClientService _mqttClients;

    public MyConsumer(IMqttClientService mqttClients)
    {
        _mqttClients = mqttClients;
    }

    public async Task RunAsync()
    {
        // connect anywhere, on demand; client id is generated when omitted
        MqttClientConnection connection = await _mqttClients.ConnectAsync("localhost", 1883);
        await connection.SubscribeTopic("hello");

        // ... later:
        await connection.DisconnectAsync();    // clean disconnect, removes itself from the manager
    }
}
```

When the host starts, `MqttHostedService` creates two startup connections (hardcoded for now):

- `localhost:11883` — the embedded broker started just before
- `localhost:1883` — the mosquitto container from docker compose

A failure to connect one of them is logged as a warning and does not prevent host startup or the other connection. On shutdown all live connections are cleanly disconnected, then the broker stops.

API surface:

```csharp
public interface IMqttClientService
{
    Task<MqttClientConnection> ConnectAsync(string host, int port, string clientId = null);
    Task DisconnectAllAsync();
    IReadOnlyCollection<MqttClientConnection> Connections { get; }
}
```

Notes:

- Subscriptions live on the **connection**, not the manager — each `MqttClientConnection` only receives the topics it subscribed to.
- Client ids must be unique per broker (duplicate ids kick the older session off); pass an explicit `clientId` or let the manager generate one.
- Since MQTTnet v5 the client no longer throws when the broker *rejects* a connection (bad credentials etc.); it only throws when the broker is unreachable. Check the printed connect result code to detect rejections.
- Hardcoded for now: protocol MQTT v5.0, the two startup connections listed above.

## Status & control API (GeoSensePlus.WebApi)

`MqttController` exposes the MQTT runtime over REST — status as well as on/off control:

| Route | Verb | Effect |
|---|---|---|
| `api/mqtt/status` | GET | Status snapshot of the broker and all client connections |
| `api/mqtt/broker/start` | POST | Start the embedded broker (idempotent) |
| `api/mqtt/broker/stop` | POST | Stop the embedded broker (idempotent) |
| `api/mqtt/clients` | POST | Connect a new client: body `{ "host": "...", "port": 1883, "clientId": "..." }` (`clientId` optional) — the runtime equivalent of the hardcoded startup connections, e.g. to retry mosquitto after it comes up |
| `api/mqtt/clients/{clientId}` | DELETE | Cleanly disconnect that client connection |

Status response example:

```json
{
  "broker": {
    "running": true,
    "port": 11883,
    "clients": [ { "clientId": "client_ab12…", "endpoint": "127.0.0.1:53122", "connectedAt": "2026-12-03T10:15:00" } ]
  },
  "clientConnections": [
    { "clientId": "client_ab12…", "host": "localhost", "port": 11883, "connected": true },
    { "clientId": "client_cd34…", "host": "localhost", "port": 1883, "connected": true }
  ]
}
```

Notes:

- "The embedded connection is working" = `broker.running` is true **and** the `clientConnections` entry on the broker port reports `connected: true`.
- Stopping the broker does not disconnect the app's own clients — they independently report `connected: false` (and a connection dropped by the broker side is automatically removed from the list).
- Connections killed by the broker/network deregister themselves automatically; `DisconnectAllAsync`/`DELETE` are for locally initiated shutdowns.

## Trying it out

Start mosquitto (from the repo root):

```
docker compose -f docker-compose-more/geosenseplus-external-services.yml up mosquitto
```

Then use the CLI (`GeoSensePlus.Cli`) — the `MqttCommand` exposes two commands:

| Command | What it does |
|---|---|
| `mqtt server` | Starts the embedded broker on 11883 and publishes test messages to topic `hello` until `q` is pressed |
| `mqtt client <host> <port>` | Connects a client to the given broker and subscribes to topic `hello` |

Examples:

```
mqtt client localhost 1883     # connect to mosquitto
mqtt client localhost 11883    # connect to the embedded broker (run 'mqtt server' in another terminal)
```

To see messages flow end-to-end on mosquitto, pair `mqtt client localhost 1883` with a publisher:

```
mosquitto_pub -h localhost -p 1883 -t hello -m "test message"
```
