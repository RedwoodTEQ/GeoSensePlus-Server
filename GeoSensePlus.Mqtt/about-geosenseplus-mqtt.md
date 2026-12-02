# GeoSensePlus.Mqtt

MQTT integration library for GeoSense+. Built on [MQTTnet](https://github.com/dotnet/MQTTnet) **5.2.0** (client from the `MQTTnet` package, embedded broker from the `MQTTnet.Server` package), speaking MQTT protocol v5.0.

The library provides two independent pieces:

| Service | What it is | Where it connects |
|---|---|---|
| `IMqttService` | An embedded MQTT broker (MQTTnet server) that the app hosts in-process | Listens on TCP **11883** |
| `IMqttClientService` | A thin MQTT client wrapper for connecting to an external broker | Connects to the **mosquitto** container at `localhost:1883` |

```
                     ┌─────────────────────────────┐
 GeoSensePlus.WebApi │  IMqttService (embedded     │  listens :11883
 (hosts the broker)  │  MQTTnet broker)            │◄── any external MQTT client
                     └─────────────────────────────┘
                     ┌─────────────────────────────┐
 any app part        │  IMqttClientService         │  connects :1883
 needing to consume  │  (MQTTnet client)           │──► mosquitto (docker compose)
                     └─────────────────────────────┘
```

## Registration

### In a web host (GeoSensePlus.WebApi)

One call in `Startup.ConfigureServices`:

```csharp
services.AddMqtt();
```

This registers:

- `IMqttService` → `MqttService` as a **singleton** — the embedded broker
- `IMqttClientService` → `MqttClientService` as a **singleton** — connected automatically when the host starts
- `MqttHostedService` — an `IHostedService` that starts/stops the embedded broker and connects/disconnects the MQTT client together with the host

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

## Using the client (`IMqttClientService`)

```csharp
public class MyConsumer
{
    private readonly IMqttClientService _mqttClient;

    public MyConsumer(IMqttClientService mqttClient)
    {
        _mqttClient = mqttClient;
    }

    public async Task RunAsync()
    {
        await _mqttClient.ConnectAsync();        // connects to localhost:1883 (mosquitto), prints the CONNACK result code
        await _mqttClient.SubscribeTopic("hello"); // prints the subscribe result code per topic filter
        // received messages are printed to the console (topic, payload, QoS, retain)
    }
}
```

Notes:

- When the host starts, `MqttHostedService` connects the client automatically (a connect failure is logged as a warning and does not prevent the host from starting). Applications that resolve `IMqttClientService` get the already-connected singleton — call `ConnectAsync` only if you manage the lifetime yourself (as the CLI's `mqtt client` command does).
- Since MQTTnet v5 the client no longer throws when the broker *rejects* a connection (bad credentials etc.); it only throws when the broker is unreachable. Check the printed connect result code to detect rejections.
- Hardcoded for now: broker address `localhost:1883`, client id `Client1`, protocol MQTT v5.0.

## Trying it out

Start mosquitto (from the repo root):

```
docker compose -f docker-compose-more/geosenseplus-external-services.yml up mosquitto
```

Then use the CLI (`GeoSensePlus.Cli`) — the `MqttCommand` exposes two commands:

| Command | What it does |
|---|---|
| `mqtt server` | Starts the embedded broker on 11883 and publishes test messages to topic `hello` until `q` is pressed |
| `mqtt client` | Connects to mosquitto on 1883 and subscribes to topic `hello` |

The client talks to **mosquitto**, not to the embedded broker, so to see messages flow end-to-end pair `mqtt client` with a publisher on mosquitto, e.g.:

```
mosquitto_pub -h localhost -p 1883 -t hello -m "test message"
```

(or `mosquitto_sub -t hello` on 1883 to consume what the app publishes elsewhere).
