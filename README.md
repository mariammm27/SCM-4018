# SCM-4018: Events Booking / Ticket Capacity

Individual assignment: Microservices and API Integration (Lectures 4, 5, 6).

| Item | Value |
|---|---|
| Student ID | 2124017 |
| Assignment number (N) | 4018 (last four digits 4017 + 1) |
| Project | Events: Booking (Service A) / Ticket capacity (Service B) |
| Business rule | Reserve **no more than 3 seats per booking** |
| Namespace | `scm-4018` |
| Images | `scm-4018-booking:1.1`, `scm-4018-ticket:1.0` |

## Initial capacities (capacity = N + 20 = 4038)

| Resource | Seats |
|---|---|
| 4018-R1 | 4038 |
| 4018-R2 | 4043 |
| 4018-R3 | 4048 |

The same values are stored in `assignment-config.json`.

## Architecture

- **Service A: BookingService** (port 5001) owns transactions. It exposes REST, SOAP (`/soap`, WSDL in `soap/availability.wsdl`) and WebSocket (`/ws`).
- **Service B: TicketService** (port 5002) owns capacity and exposes gRPC (`TicketService/Protos/ticket.proto`).
- Service A calls Service B through gRPC for every read or change of availability. If Service B fails, no successful booking is returned.
- Storage is in memory, with one replica per service. `POST /api/reset` (admin only) restores the seed data.

## Versions

| Tool | Version |
|---|---|
| .NET SDK / ASP.NET Core | 10.0.405 |
| CoreWCF (SOAP) | 1.9.2 |
| Grpc.AspNetCore (Service B) | 2.64.0 |
| Grpc.Net.ClientFactory / Grpc.Tools / Google.Protobuf | 2.85.0 / 2.86.0 / 3.37.0 |
| JwtBearer | 10.0.x |
| Microsoft.AspNetCore.OpenApi | 10.0.16 |
| Docker | 29.10.2 |
| kind / kubectl | 0.30.0 / v1.37.4 |
| OS | macOS Tahoe (Intel) |

## Setup and token generation

```bash
# one-time: create a secret signing key OUTSIDE the repository
openssl rand -hex 32 > ~/.scm-jwt-key
export JWT_KEY=$(cat ~/.scm-jwt-key)

# generate dummy tokens (role, optional lifetime in seconds)
./make-token.sh user
./make-token.sh admin
./make-token.sh user -60     # already expired, to test rejection
```

Tokens are HS256 JWTs (issuer `scm-4018`, audience `scm-4018-api`). The key is never committed. Locally it comes from `JWT_KEY`, and in Kubernetes from the Secret `scm-4018-secrets`.

## Run locally

```bash
# terminal 1
cd TicketService && dotnet run --no-launch-profile --urls http://localhost:5002
# terminal 2
export JWT_KEY=$(cat ~/.scm-jwt-key)
cd BookingService && dotnet run --no-launch-profile --urls http://localhost:5001
```

Example (create a booking of 2 seats):

```bash
curl -i -X POST http://localhost:5001/api/bookings \
  -H "Authorization: Bearer $(./make-token.sh user)" \
  -H "Content-Type: application/json" \
  -d '{"resourceId":"4018-R1","seats":2}'
```

Rules: any valid token can POST and GET. Only `admin` can PUT, DELETE and reset (a valid non-admin token gets 403). Missing, invalid or expired tokens get 401.

API documentation with request and response examples: `openapi/openapi.yaml`.

## Tests

```bash
export JWT_KEY=$(cat ~/.scm-jwt-key)
BASE_URL=http://localhost:5001 ./Tests/api-tests.sh   # 73 checks (script calls /api/reset)
dotnet test Tests                                      # unit tests
./soap/test-soap.sh                                    # SOAP valid response and fault
```

The integration script covers JWT rejection, role restrictions, REST CRUD, the 3-seat boundary, insufficient capacity, duplicate cancel, SOAP response and fault, WebSocket notifications, gRPC failure (Service B down) and that failed operations leave state unchanged. Results are in `evidence/task7-test-results.txt`.

WebSocket demo: `export TOKEN=$(./make-token.sh user)` then `dotnet run --project TestClient`. It subscribes to a resource and prints events (transactionId, resourceId, eventType, remaining) when a booking is created, updated or cancelled via REST.

## Docker, Kubernetes and pipeline

```bash
./pipeline.sh     # build -> unit tests -> API tests -> docker build -> kind load -> deploy
```

The pipeline stops on the first failure and writes its log to `evidence/task6c-pipeline-log.txt`. Manifests are in `k8s/` (namespace, Deployments and Services, Secret created at deploy time from `JWT_KEY`).

Test the cluster through local port-forwarding only (SOAP and gRPC are not exposed publicly):

```bash
kubectl -n scm-4018 port-forward svc/booking-service 5001:5001
```

Rolling update demo:

```bash
kubectl -n scm-4018 set image deployment/booking booking=scm-4018-booking:1.1
kubectl -n scm-4018 rollout status deployment/booking
```

## Evidence

Logs and screenshots are in `evidence/` (Docker run and inter-service test, Kubernetes deployment and rolling update, test results, pipeline log, OpenAPI view).

## Sources of external code and tools

- Project templates from `dotnet new` (webapi, grpc, xunit, console).
- Libraries listed under Versions (ASP.NET Core, CoreWCF, gRPC, JwtBearer).
- I used an AI assistant (Claude) to help me learn and set up the project and to draft code, which I tested and reviewed.
- Dummy accounts and data only. HTTP, ws and h2c are used only in a local development environment.
