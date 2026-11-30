#!/usr/bin/env bash
# Decides which CI jobs a change needs, from the paths it touches.
#
# Usage: changed-paths.sh <file with one changed path per line>
# A line "FORCE_ALL" (the diff could not be computed) switches every job on.
# Prints key=value lines in the GITHUB_OUTPUT format; .github/workflows/ci.yml reads them.
#
# The rules follow what each job really reads, not only its own folder: the web build turns
# docs/kilavuz into the in-app guide and reads the two scientific JSON files, the identity image
# copies two JSON files out of web-app, and science-service compiles controllers from catalog and compound.
set -euo pipefail

changed_list="$1"

# True when a changed path starts with one of the given prefixes.
touches() {
  if grep -qx 'FORCE_ALL' "$changed_list"; then return 0; fi
  local prefix
  for prefix in "$@"; do
    if awk -v prefix="$prefix" 'index($0, prefix) == 1 { found = 1 } END { exit !found }' "$changed_list"; then
      return 0
    fi
  done
  return 1
}

flag() { if "$@"; then echo true; else echo false; fi; }

# A change to the pipeline itself, to compose or to the shared container files re-runs everything.
infra=('.github/' 'docker-compose' 'docker/')

elements_json='catalog-service/Element.Services.Element.Infrastructure/Data/scientific-elements.json'
compounds_json='compound-service/Element.Services.Compound.Infrastructure/Data/scientific-compounds.json'
web_inputs=('web-app/' 'docs/kilavuz/' "$elements_json" "$compounds_json")
science_inputs=("${web_inputs[@]}" 'science-service/' 'shared-lib/Science/'
  'catalog-service/Element.Services.Element.API/Controllers/ScientificElementsController.cs'
  'compound-service/Element.Services.Compound.API/Controllers/ScientificCompoundsController.cs')
dotnet_inputs=('gateway-service/' 'identity-service/' 'catalog-service/' 'compound-service/'
  'shipment-service/' 'notification-service/' 'science-service/' 'shared-lib/' 'deploy/tests/')

echo "web=$(flag touches "${web_inputs[@]}" "${infra[@]}")"
echo "order=$(flag touches 'order-service/' 'shared-lib/' "${infra[@]}")"
echo "dotnet=$(flag touches "${dotnet_inputs[@]}" "${infra[@]}")"
# The integration suite runs the .NET services, the built order-service and the wallet image together.
echo "integration=$(flag touches "${dotnet_inputs[@]}" 'order-service/' 'wallet-service/' "${infra[@]}")"
# The Playwright specs drive the web app against a running science-service.
echo "e2e=$(flag touches "${science_inputs[@]}" "${infra[@]}")"

java=()
for service in wallet-service inventory-service; do
  if touches "$service/" "${infra[@]}"; then java+=("\"$service\""); fi
done
echo "java=[$(IFS=,; echo "${java[*]-}")]"

# One {"service", "compose"} entry per image whose build inputs changed; the images job builds each one.
images=()
add_image() {
  local service="$1" compose="$2"
  shift 2
  if touches "$@" "${infra[@]}"; then
    images+=("{\"service\":\"$service\",\"compose\":\"$compose\"}")
  fi
}
add_image postgres             docker-compose.yml 'docker/'
add_image identity-service     docker-compose.yml 'identity-service/' 'shared-lib/' 'web-app/src/data/known-compounds.json' 'web-app/src/data/lessons.json'
add_image catalog-service      docker-compose.yml 'catalog-service/' 'shared-lib/'
add_image compound-service     docker-compose.yml 'compound-service/' 'shared-lib/'
add_image shipment-service     docker-compose.yml 'shipment-service/' 'shared-lib/'
add_image notification-service docker-compose.yml 'notification-service/' 'shared-lib/'
add_image gateway-service      docker-compose.yml 'gateway-service/' 'shared-lib/'
add_image order-service        docker-compose.yml 'order-service/'
add_image wallet-service       docker-compose.yml 'wallet-service/'
add_image inventory-service    docker-compose.yml 'inventory-service/'
add_image web-app              docker-compose.yml "${web_inputs[@]}"
add_image science              docker-compose.science.yml "${science_inputs[@]}"
echo "images=[$(IFS=,; echo "${images[*]-}")]"
