# Testing by Hand

Call your running service from the terminal. For automated tests, see [Unit testing](./unit-testing.md).

You need the [NATS CLI](./installation.md#installing-nats-cli), and `jq` if you like formatted JSON. Start the service with `ENABLE_NATS_CONSUMERS=True`.

## Send a message

| You want to | Command |
| --- | --- |
| Send a request and see the reply | `nats request orders.get '{"id":"42"}'` |
| Publish without a reply | `nats pub orders.viewed '{"orderId":"42"}'` |
| Publish to a stream, and see that it was stored | `nats pub -J orders.created '{"orderId":"42"}'` |
| Watch a subject | `nats sub 'orders.>'` |
| Call a REST endpoint | `curl localhost:8080/readyz` |

Quote subjects with `>` or `*`, or your shell will interpret them.

Useful flags:

```bash
# only the reply, for jq or a file
nats request --raw orders.get '{"id":"42"}' | jq

# wait longer than the default 5 seconds
nats request --timeout 30s reports.build '{"year":2026}'

# headers, one -H each
nats request -H "x-tenant-id:acme" orders.get '{"id":"42"}'

# the message from a file
nats request orders.create "$(cat payloads/create-order.json)"
```

`nats request` ignores text piped into it, so use `"$(cat file)"`.

For a consumer that takes `NatsMsg<string>`, plain text such as `hello` works too.

## Keep the calls in the repository

Put one small script per call in a `nats/` folder. Together they are a lightweight collection of examples that anyone can run:

```bash
#!/usr/bin/env bash
# usage: ./nats/get-order.sh 42
nats request --raw orders.get "{\"id\":\"$1\"}" | jq
```

```bash
chmod +x nats/*.sh
./nats/get-order.sh 42
```

Don't use them as tests in CI. `nats request` exits with code 0 even when nobody answers, so the step passes.

## Look at a stream

```bash
nats stream ls
nats stream view ORDERS               # the messages
nats consumer info ORDERS orders-worker # waiting, unacknowledged and redelivered messages
```

Your service does not create streams or consumers. To create them locally, see [Additional setup](./additional-setup.md#streams-and-consumers).

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `No responders are available` | The service is not running, its consumers are off, or the subject differs | Look for `NATS consumers are disabled` in its log, and compare the subjects |
| Nothing for 5 seconds, then no reply | The handler threw, or returned no reply | Look at the service's log |
| `nats: error: nats: no responders available` with `nats pub -J` | No stream has this subject | Create the stream |
| Connection refused | NATS is not running, or another context is selected | `nats server check connection`, `nats context ls` |
| The handler is not called, and the log mentions validation | The message fails its [validation rules](./schema.md) | Fix the payload |

---

[Back to documentation index](./README.md)
