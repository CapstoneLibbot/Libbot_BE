# LiBot robot MQTT protocol

The API and robot runtimes use MQTT 3.1.1 over TLS on port 8883. Each runtime
uses a separate Mosquitto username (`real` or `sim`); the backend uses the
`backend` username. Keep each password unique. Mosquitto enforces topic access
with `mqtt/acl.conf`.

## Topics

| Topic | Publisher | Purpose | QoS |
| --- | --- | --- | --- |
| `libot/v1/{runtime}/backend/command` | Backend | Workflow, navigation and robot commands | 1 |
| `libot/v1/{runtime}/robot/command-reply` | Robot | Command result with the same correlation ID | 1 |
| `libot/v1/{runtime}/robot/telemetry` | Robot | Pose, battery, navigation and mapping state | 0 |
| `libot/v1/{runtime}/robot/map` | Robot | Occupancy grid updates | 1 |
| `libot/v1/{runtime}/robot/status` | Robot | Retained online state and offline will | 1 |
| `libot/v1/{runtime}/robot/rpc-request` | Robot | Request/reply call for an allow-listed backend operation | 1 |
| `libot/v1/{runtime}/robot/event` | Robot | Job execution state and completion callback | 1 |
| `libot/v1/{runtime}/backend/rpc-reply` | Backend | Result for a robot RPC or event | 1 |

`{runtime}` is exactly `real` or `sim`. Envelopes include `messageId`,
`execution_mode`, `operation`, `sentAtUtc`, and `payload`. Commands and RPCs also use
`correlationId` and `expiresAtUtc`; handlers reject a mismatched runtime ID.
The backend correlates command replies. The robot caches recent command IDs,
and the backend caches recent RPC message IDs, so duplicate QoS 1 deliveries
reuse the original result instead of repeating a workflow or database action.

## RPC operations

Robot JSON calls use named operations in `RobotMqttRpcDispatcher`; they cannot
select an arbitrary backend URL or HTTP route. Current operations cover
`maps.*`, `books.*`, `facilities.*`, `simulation.books.*`,
`simulation.facilities.*`, `inventory.*`, `patrol.*`,
`job.execution.state`, `job.execution.completed`, and
`media.upload-token`. The dispatcher forwards JSON operations through the
existing API pipeline so its validation, application services and database
logic remain in place.

Camera streams and image/evidence uploads remain HTTP. The robot requests a
short-lived Robot-role JWT over MQTT before uploading images to the existing
media endpoints. Keep `LIBOT_BACKEND_URL` configured for these transfers.

## Setup

Run `scripts/setup-mqtt-broker.sh <mqtt-data-dir> <public-broker-host>` on the
backend host. It creates a private CA, a broker certificate with the supplied
DNS name or IPv4 address, and password hashes for all three users. Copy only
`<mqtt-data-dir>/certs/ca.crt` to the robot. Do not copy `private/ca.key`,
`passwords`, or `certs/server.key` to a robot or Git.

The Azure deploy script creates a persistent Mosquitto container and attaches
it and the API to `libot-network`. Allow inbound port 8883 to the VM and leave
SQL Server's 1433 private.
