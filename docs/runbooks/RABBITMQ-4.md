# RabbitMQ 3.13 to 4.4 runbook

Decision date: 2026-11-30.

## What changed and why

- `docker-compose.yml` runs `rabbitmq:4.4-management-alpine` instead of `rabbitmq:3-management-alpine`.
- The broker's data volume is now `rabbitmq4_data`. The old `rabbitmq_data` volume is not mounted any more and is not deleted.

Why: community support for the 3.13 series ended on 2024-09-30, so the broker no longer received security fixes. On 2026-11-30 the supported series were 4.4 (until 2027-07-31) and 4.3 (until 2027-01-31).

Why a new volume instead of an in-place upgrade: RabbitMQ 4.4 cannot open a 3.13 data directory. The supported in-place path is 3.13, then 4.2 with every stable feature flag enabled (including `khepri_db`, which moves the metadata from Mnesia to Khepri), then 4.4. That is two upgrades with manual steps on the server between them. This broker holds nothing that is worth that:

- every service declares its own exchanges and queues when it connects;
- the only user is created from `RABBITMQ_DEFAULT_USER` and `RABBITMQ_DEFAULT_PASS` on the first start of an empty volume;
- events are written to each service's outbox table first, so an event that was not published yet is published to the new broker.

So the 4.4 broker starts empty and the stack rebuilds the topology on its own.

## What can be lost

A message that the old broker had confirmed but no consumer had taken yet stays behind in `rabbitmq_data`. For an order in flight, the saga timeout sweeper (`order-service/src/saga/timeoutSweeper.ts`, 120 to 180 seconds per state) fails the order and starts the compensation on the new broker. A compensation message that was itself still queued at the moment of the switch is not replayed. That is why the queues are checked before the deploy.

Messages parked in `*_failed`, `*_error` and `*_skipped` queues are not carried over either. Look at them before the deploy if you still need them.

## Before the deploy (production)

The container name below is the production one from `docker-compose.public.yml`; locally it is `element-rabbitmq`.

1. Confirm what runs today:

   ```bash
   docker exec element-prod-rabbitmq rabbitmqctl version
   ```

2. Check that the work queues are empty:

   ```bash
   docker exec element-prod-rabbitmq rabbitmqctl list_queues name messages messages_unacknowledged
   ```

   Every queue except the parking queues should show 0 and 0. If one does not, wait and run it again. Orders finish in a few seconds.

3. Optional, for a strictly quiet switch: stop the gateway so no new order arrives, then repeat step 2.

   ```bash
   docker compose -p element-prod --env-file docker/.env.public.prod \
     -f docker-compose.yml -f docker-compose.public.yml stop gateway-service
   ```

## Deploy

The usual command. It recreates the broker container on the new volume. Services that were not rebuilt keep running: they lose their connection, connect again and declare their exchanges and queues on the empty broker. The order service does this by exiting, and Docker restarts it.

```bash
git pull && ./deploy/scripts/server-up.sh
```

## Verify

```bash
docker exec element-prod-rabbitmq rabbitmqctl version          # 4.4.x
docker exec element-prod-rabbitmq rabbitmq-diagnostics -q check_running
docker exec element-prod-rabbitmq rabbitmqctl list_queues name messages consumers
```

Each service queue should have a consumer. If one still has none after two minutes, restart that service (`docker restart <container>`). Then place one order in the web app and watch it reach `Completed`.

## Roll back

Revert the commit that changed the image and the volume name, then run `server-up.sh` again. The 3.13 broker comes back on `rabbitmq_data` exactly as it was stopped. Messages published to the 4.4 broker in the meantime stay in `rabbitmq4_data`.

## Clean up

After a week without a rollback, remove the old volume. This deletes the 3.13 data for good, so do it only when you are sure:

```bash
docker volume ls --filter name=rabbitmq_data      # element-prod_rabbitmq_data
docker volume rm element-prod_rabbitmq_data
```

## Next upgrades

The image tag pins the minor series on purpose. RabbitMQ supports an upgrade only from the neighbouring series (4.4 takes data from 4.2 and 4.3), so move one series at a time: change the tag, enable all stable feature flags after each move, and read the release notes of the target series first.

```bash
docker exec element-prod-rabbitmq rabbitmqctl enable_feature_flag all
```

## What was verified, and what was not

- Verified in CI: the .NET services (MassTransit 8.3.4 at the time), the Node order service (amqplib 0.10.9) and the Java wallet service run their integration tests against a fresh `rabbitmq:4.4-management-alpine` broker.
- Not verified: the switch on the production server. Nobody has run this runbook there yet; update this section after the first run.
- Not covered by an integration test: inventory-service against the broker. Its RabbitMQ classes are the same code as wallet-service's.

Sources: [RabbitMQ release information](https://www.rabbitmq.com/release-information), [Upgrading RabbitMQ](https://www.rabbitmq.com/docs/upgrade), [Feature flags](https://www.rabbitmq.com/docs/feature-flags), [Khepri and upgrades](https://www.rabbitmq.com/docs/metadata-store/how-to-enable-khepri), [Memory threshold](https://www.rabbitmq.com/docs/memory).
