# ADR: One service owns the scientific API, and both products run it

- **Status:** Accepted
- **Date:** 2026-12-23
- **Context:** `/api/v2` was served from two places at once. In the platform, catalog-service answered `/api/v2/elements` and compound-service `/api/v2/compounds`, each with its own JSON file and a query engine in `shared-lib/Science`. In the atlas-only product, science-service compiled the same controllers, engine and data as linked files. So a feature was either written into two services that have nothing to do with chemistry, or it existed only in the small product: `/api/v2/coverage` answered on port 5080 and not behind the gateway. Search over elements and compounds together, molar mass and equation balancing need both catalogues in one process and had no home at all.

## Decision

science-service is the only owner of `/api/v2`: the element and compound records, the query engine and the chemistry rules.

- **One code base, two images.** `science-service/Dockerfile` has a target `api` (the API alone, used by `docker-compose.yml`, host port 5009) and a default target `site` (the API with the web app inside, used by `docker-compose.science.yml`, port 5080). Both run the same code on the same data.
- **One route.** The gateway sends everything under `/api/v2/**` to science-service. A new v2 endpoint needs no change in the gateway.
- **The data moved with the owner.** `scientific-elements.json` and `scientific-compounds.json` live in `science-service/Data/` and are part of the image. The scripts that refresh them, the web app's build and the JSON schemas read them there.
- **catalog-service and compound-service keep v1 only:** prices, the market and the shop's product list. `shared-lib` lost its science folder, because a library shared by every service is no place for the rules of one.
- **The contract is a file.** `web-app/public/openapi.json` describes v2 and is served at `/api/v2/openapi.json`. `OpenApiContractTests` fails when the document and the running service differ.
- **It depends on nothing.** No database, broker, Redis, secret or project reference. The records are read once at startup and checked; with incomplete data the service does not start.

Options not taken:

- *Keep the split and share more code.* It works for list and detail, but search, molar mass and coverage need elements and compounds in one process, so one of the two services would have had to load the other's data.
- *Put v2 into the gateway.* One container less. But the gateway decides who may pass, and it would have to be redeployed for every correction of a melting point.
- *Load the records into PostgreSQL.* The data changes with a release, not at run time, and fits in memory. A database would add a migration, a seed step and a way to be down, and would make the atlas-only product impossible to run as one container.
- *A read model fed by events.* There is no source system that changes, so there is nothing to subscribe to.

## Consequences

- The platform has one more container (host port 5009, 127.0.0.1 only).
- **The gateway and science-service go out together.** An older gateway sends `/api/v2` to catalog-service and compound-service, which now answer 404 there. The new gateway without science-service answers 502.
- Changing a scientific value means building science-service again. Until then the old image serves the old value, and its ETag stays the same.
- `Api__RequestsPerMinute` limits clients to 300 requests a minute in the atlas-only product. In the platform it is 0, because the gateway counts and every request comes from the gateway's address.
- A price or a stock figure never appears in v2 and v2 values never appear in v1. The few physical facts catalog-service shows on its v1 pages are its own seed data. Whoever needs sourced numbers uses v2.
- identity-service checks discoveries against `web-app/src/data/known-compounds.json` and not against science-service, so learning works when the scientific API is down.
