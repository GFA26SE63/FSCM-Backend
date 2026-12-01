#!/usr/bin/env bash
set -euo pipefail

# Use the existing mirror credential only for authenticated, read-only build queries.
[[ "${SOURCE_SHA:-}" =~ ^[0-9a-fA-F]{40}$ ]] || { echo 'SOURCE_SHA must be a full commit SHA.'; exit 1; }
[[ -n "${AZURE_DEVOPS_PAT:-}" ]] || { echo 'AZURE_DEVOPS_PAT is missing.'; exit 1; }
branch="${AZURE_BRANCH:-main}"
[[ "$branch" == main || "$branch" == develop ]] || { echo 'Expected main or develop.'; exit 1; }
base='https://dev.azure.com/workinghaidoan2901/FSCM/_apis/build'
response_file="$(mktemp)"
trap 'rm -f "$response_file"' EXIT

query() {
  local status
  status="$(curl --silent --show-error --user ":$AZURE_DEVOPS_PAT" --output "$response_file" --write-out '%{http_code}' "$1")"
  if [[ "$status" != 200 ]]; then
    echo "Azure DevOps build query returned HTTP $status. The mirror credential needs Build (Read) permission; deployment status is unverified."
    jq -r '.message // empty' "$response_file" 2>/dev/null || true
    return 1
  fi
  jq -e 'type == "object"' "$response_file" >/dev/null || { echo 'Azure DevOps returned an invalid JSON build response.'; return 1; }
}

build_id=''
for attempt in {1..90}; do
  query "$base/builds?branchName=refs%2Fheads%2F$branch&queryOrder=queueTimeDescending&%24top=50&api-version=7.1"
  build="$(jq -c --arg sha "$SOURCE_SHA" --arg repo "$AZURE_REPOSITORY" '[.value[] | select(.sourceVersion == $sha and .repository.name == $repo)] | first // empty' "$response_file")"
  if [[ -n "$build" ]]; then
    build_id="$(jq -r '.id' <<<"$build")"
    status="$(jq -r '.status' <<<"$build")"
    result="$(jq -r '.result // "pending"' <<<"$build")"
    url="https://dev.azure.com/workinghaidoan2901/FSCM/_build/results?buildId=$build_id"
    echo "Azure build $build_id: $status / $result ($url)"
    if [[ "${AZURE_SNAPSHOT:-}" == 1 ]]; then
      query "$base/builds/$build_id/timeline?api-version=7.1"
      jq -r '.records[] | select(.type == "Stage" or .type == "Job" or .result == "failed") |
        [.name, .state, (.result // "pending"), (.log.id // "")] | @tsv' "$response_file"
      jq -r '.records[] | .issues[]? | select(.type == "error") | .message' "$response_file"
      jq -r '.records[] | select((.type + " " + .name) | test("approval|check.?point|environment"; "i")) |
        [.name, .type, .state, (.result // "pending")] | @tsv' "$response_file"
      query "$base/builds?statusFilter=inProgress,notStarted&queryOrder=queueTimeDescending&%24top=12&api-version=7.1"
      jq -r '.value[] | [.id, .definition.name, .sourceBranch, .status, (.startTime // "")] | @tsv' "$response_file"
      query "$base/builds/$build_id/timeline?api-version=7.1"
      if [[ "$status" == completed && "$result" != succeeded ]]; then
        mapfile -t failed_logs < <(jq -r '[.records[] | select(.type == "Task" and .result == "failed" and .log.id != null) | .log.id] | unique[]' "$response_file")
        for log_id in "${failed_logs[@]}"; do
          [[ "$log_id" =~ ^[0-9]+$ ]] || continue
          curl --silent --show-error --user ":$AZURE_DEVOPS_PAT" -H 'Accept: text/plain' \
            "$base/builds/$build_id/logs/$log_id?api-version=7.1" |
            grep -Ei 'error|failed|migration|identity|database|already|exception|setting|branch' |
            grep -Eiv 'password|ConnectionString=|Bearer|Authorization' | tail -n 35 || true
        done
      fi
      jq -r '.records[] | select(.type == "Task" and .state == "inProgress") |
        [.name, (.startTime // ""), (.log.id // "")] | @tsv' "$response_file"
      active_log="$(jq -r '[.records[] | select(.type == "Task" and .state == "inProgress" and .log.id != null) | .log.id] | first // empty' "$response_file")"
      if [[ -z "$active_log" ]]; then
        query "$base/builds/$build_id/logs?api-version=7.1"
        jq -r '.value | sort_by(.id) | .[-6:][] | [.id, .lineCount, .lastChangedOn] | @tsv' "$response_file"
        active_log="$(jq -r '[.value[].id] | max // empty' "$response_file")"
      fi
      if [[ "$active_log" =~ ^[0-9]+$ ]]; then
        curl --silent --show-error --user ":$AZURE_DEVOPS_PAT" -H 'Accept: text/plain' \
          "$base/builds/$build_id/logs/$active_log?api-version=7.1" |
          grep -Ei 'passed|failed|timeout|error|Starting test execution|Collecting|Total tests|Waiting for' |
          tail -n 12 || true
      fi
      for prior_id in 126 131; do
        query "$base/builds/$prior_id/timeline?api-version=7.1"
        jq -r --arg id "$prior_id" '.records[] | select(.type == "Stage") |
          [$id, .name, .state, (.result // ""), (.startTime // ""), (.finishTime // "")] | @tsv' "$response_file"
      done
      exit 0
    fi
    if [[ "$status" == completed ]]; then
      printf 'Azure build: [%s](%s) — %s\n' "$build_id" "$url" "$result" >>"$GITHUB_STEP_SUMMARY"
      if [[ "$result" != succeeded ]]; then
        query "$base/builds/$build_id/timeline?api-version=7.1"
        jq -r '.records[] | select(.result == "failed") | .name, (.issues[]?.message // empty)' "$response_file"
        exit 1
      fi
      exit 0
    fi
  else
    echo "Waiting for Azure build of $AZURE_REPOSITORY at $SOURCE_SHA (attempt $attempt/90)."
    [[ "${AZURE_SNAPSHOT:-}" != 1 ]] || exit 0
  fi
  sleep 20
done
echo "Timed out waiting for the matching Azure deployment for $branch. Check its Azure pipeline and environment approvals."
if [[ -n "$build_id" ]]; then
  query "$base/builds/$build_id/timeline?api-version=7.1"
  jq -r '.records[] | select(.type == "Stage" or .type == "Job") | [.name, .state, (.result // "pending")] | @tsv' "$response_file"
fi
exit 1
