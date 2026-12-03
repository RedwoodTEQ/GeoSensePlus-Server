# GeoSensePlus.Mqtt

MQTT integration library for GeoSense+. Built on [MQTTnet](https://github.com/dotnet/MQTTnet) **5.2.0** (client from the `MQTTnet` package, embedded broker from the `MQTTnet.Server` package), speaking MQTT protocol v5.0.

The library provides two independent pieces:

| Service | What it is | Where it connects |
|---|---|---|
| `IMqttBrokerService` | An embedded MQTT broker (MQTTnet server) that the app hosts in-process | Listens on TCP **11883** |
| `IMqttClientService` | A manager for the **outbound clients** this app creates | Connects to any broker on demand (embedded or external) |

```
                     ┌─────────────────────────────┐
 GeoSensePlus.WebApi │  IMqttBrokerService         │  listens :11883
 (hosts the broker)  │  (embedded MQTTnet broker)  │◄── broker clients (incl. an outbound one)
                     └─────────────────────────────┘
                     ┌─────────────────────────────┐
 any app part        │  IMqttClientService         │  manages outbound MqttClientConnection instances:
 needing to consume  │  (outbound client manager)  │  startup: :11883 (embedded) + :1883 (mosquitto),
                     └─────────────────────────────┘  more on demand via ConnectAsync(host, port)
```

## Registration

### In a web host (GeoSensePlus.WebApi)

One call in `Startup.ConfigureServices`:

```csharp
services.AddMqtt();
```

This registers:

- `IMqttBrokerService` → `MqttBrokerService` as a **singleton** — the embedded broker
- `IMqttClientService` → `MqttClientService` as a **singleton** — the outbound client manager
- `MqttHostedService` — an `IHostedService` that starts/stops the embedded broker and connects/disconnects the client connections together with the host

### In the CLI (no generic host)

`GeoSensePlus.Cli` registers the services directly, without the hosted service, so the broker must be started manually (see `mqtt server` below):

```csharp
services.AddTransient<IMqttBrokerService, MqttBrokerService>();
services.AddSingleton<IMqttClientService, MqttClientService>();
```

## Using the embedded broker (`IMqttBrokerService`)

The broker starts automatically with the host (via `MqttHostedService`) and logs all broker activity through `ILogger`: client connect/disconnect, topic subscribe/unsubscribe, and every published message (client id, topic, payload).

Publishing a message to all subscribers of a topic (the message is injected directly at the broker, no connecting client needed):

```csharp
public class MessageController : ControllerBase
{
    private readonly IMqttBrokerService _mqttSvc;

    public MessageController(IMqttBrokerService mqttSvc)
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
public interface IMqttBrokerService
{
    int Port { get; }                          // 11883
    bool IsStarted { get; }                    // whether the broker is listening
    Task StartAsync();                         // start listening on the configured port (idempotent)
    Task StopAsync();                          // stop and dispose the broker (idempotent)
    Task PublishAsync(string topic, string message);  // inject a message at the broker
    Task<IReadOnlyList<MqttBrokerClient>> GetClientsAsync();  // clients connected to this broker
}
```

## Using the outbound clients (`IMqttClientService`)

`IMqttClientService` manages the lifetime of multiple simultaneous **outbound clients** — the connections this app creates toward brokers (the embedded one and external ones such as mosquitto). Each is a `MqttClientConnection` wrapping exactly one MQTTnet client with its own client id, subscriptions and received-message handler. This is distinct from the *broker clients* — foreign clients connected **to** the embedded broker, listed via `IMqttBrokerService.GetClientsAsync()`.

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
    Task<bool> DisconnectAsync(string clientId);
    IReadOnlyCollection<MqttClientConnection> Connections { get; }
    Task<IReadOnlyList<string>> SubscribeOnAllConnectionsAsync(string topic, Func<MqttReceivedMessage, Task> handler);  // on every live and every later connection
}
```

Notes:

- Subscriptions live on the **connection** — each `MqttClientConnection` only receives the topics it subscribed to. `SubscribeOnAllConnectionsAsync` is the exception: the manager remembers those topics and subscribes them on every connection it establishes later (in memory only, so they must be subscribed again after a restart).
- Client ids must be unique per broker (duplicate ids kick the older session off); pass an explicit `clientId` or let the manager generate one.
- Since MQTTnet v5 the client no longer throws when the broker *rejects* a connection (bad credentials etc.); it only throws when the broker is unreachable. Check the printed connect result code to detect rejections.
- Hardcoded for now: protocol MQTT v5.0, the two startup connections listed above.

### Receiving messages

`SubscribeTopic(topic)` only prints the messages. To process them, pass a handler — it is called for every message whose topic matches the filter (standard MQTT wildcards `+` and `#`), as a `MqttReceivedMessage` with the topic and the payload as text:

```csharp
MqttClientConnection connection = await _mqttClients.ConnectAsync("localhost", 1883);
await connection.SubscribeTopic("factory/line1/+", message =>
{
    Console.WriteLine($"{message.Topic} = {message.Payload}");
    return Task.CompletedTask;
});
```

- Each topic filter has **one handler per connection**: subscribing the filter again only replaces the handler.
- A handler runs on the receive loop of its connection, so it should return promptly. An exception it throws is printed and affects neither the other handlers nor the connection.
- A subscription made with `SubscribeTopic` is lost when its connection closes. Use `SubscribeOnAllConnectionsAsync` for a topic that must be received wherever this app connects, e.g. `IPointGroupService.SubscribeAsync` (GeoSensePlus.Core) subscribes a point group's path this way.

## Status & control API (GeoSensePlus.WebApi)

`MqttController` exposes the MQTT runtime over REST — status as well as on/off control. Two kinds of clients are distinguished:

- **broker clients** — foreign clients connected *to* the embedded broker (they connect in)
- **outbound clients** — client connections *this app creates* toward brokers (embedded or external)

| Route | Verb | Effect |
|---|---|---|
| `api/mqtt/status` | GET | Full status snapshot (JSON below) |
| `api/mqtt/broker/clients` | GET | List the broker clients (connected to the embedded broker) |
| `api/mqtt/broker/start` | POST | Start the embedded broker (idempotent) |
| `api/mqtt/broker/stop` | POST | Stop the embedded broker (idempotent) |
| `api/mqtt/outbound-clients` | GET | List the outbound clients this app created |
| `api/mqtt/outbound-clients` | POST | Connect a new outbound client: body `{ "host": "...", "port": 1883, "clientId": "..." }` (`clientId` optional) — the runtime equivalent of the hardcoded startup connections, e.g. to retry mosquitto after it comes up |
| `api/mqtt/outbound-clients/{clientId}` | DELETE | Cleanly disconnect that outbound client |

Status response example:

```json
{
  "broker": {
    "running": true,
    "port": 11883,
    "brokerClients": [ { "clientId": "client_ab12…", "endpoint": "127.0.0.1:53122", "connectedAt": "2026-12-03T10:15:00" } ]
  },
  "outboundClients": [
    { "clientId": "client_ab12…", "host": "localhost", "port": 11883, "connected": true },
    { "clientId": "client_cd34…", "host": "localhost", "port": 1883, "connected": true }
  ]
}
```

Notes:

- "The embedded connection is working" = `broker.running` is true **and** the `outboundClients` entry on the broker port reports `connected: true`.
- Stopping the broker does not disconnect the app's outbound clients — they independently report `connected: false` (and the one pointing at the stopped broker is automatically removed from the list).
- Outbound clients killed by the broker/network deregister themselves automatically; `DisconnectAllAsync`/`DELETE` are for locally initiated shutdowns.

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
