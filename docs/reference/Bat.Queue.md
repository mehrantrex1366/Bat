# Bat.Queue

`src/Queue/Bat.Queue` · namespace `Bat.Queue` · depends on Bat.Core, RabbitMQ.Client 7, Experimental.System.Messaging.

## RabbitMQ
- `RabbitConfiguration { HostName, Port (0 = default), Username, Password }` via `IOptions<RabbitConfiguration>`.
- `IRabbitService` / `RabbitService.CreateConnection([ConnectionFactory])` — always a new connection (caller owns it).
- `IRabbitProducer` / `RabbitProducer`:
  - `Publish<T>(message, exchangeName = null, routingKey = "", mandatory, headers)` — JSON (UTF-8) body,
    `ContentType = application/json`; exchange = `"{exchangeName}_Exchange"` or `"Bat_Exchange"`. One connection + channel per
    producer instance, created lazily, reused, recreated if closed; publishes are serialized. **Register as singleton** (or reuse the instance).
  - `Publish<T, TProperties>(IConnection, …)` — uses the caller's connection with a short-lived channel (caller keeps ownership).
  - Exchanges are not declared by the producer — the consumer side declares them.
- `IRabbitConsumer` / `RabbitConsumer.Subscribe(Action<string, object> onMessage, queueName, exchangeName, routingKey,
  exchangeType = Direct, durable = true, autoDelete = false, consumerTag, arguments)` — declares `"{queue}_Queue"`
  and `"{exchange}_Exchange"`, binds, consumes with **autoAck = true** (messages are lost if the handler fails).
  The queue is non-exclusive. RabbitMQ 4.3 and later reject `durable: false` with the default broker configuration.
  Keep `durable: true` and use `autoDelete: true` if the queue should be deleted when its last consumer disconnects.
  See [RabbitMQ queue durability](https://www.rabbitmq.com/docs/queues#durability).
  The handler receives the UTF-8 body and the `BasicDeliverEventArgs` and runs via `Task.Run`.
  `DisposeAsync` closes the channel and the connection (also when the connection was passed in).

## Telemetry

RabbitMQ.Client emits publisher and subscriber spans. Starting with Bat 11.1.0 the `Bat.Queue` meter also publishes
`bat.queue.rabbitmq.operation.duration` in seconds. Its `bat.queue.operation` tag is `publish` or `process`, and
`bat.queue.result` is `success` or `error`. Publish duration covers the client publish call, and process duration
covers the Bat message handler. Subscribe to the meter and span sources with [OpenTelemetry in Bat.AspNetCore](../telemetry.md).

## MSMQ
`IMsmQueue` interface only (`Send<T>`, `Receive<T>`); Windows-only technology, no implementation in the package.
