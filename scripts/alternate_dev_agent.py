"""Run the existing DEV Azure pipeline on an ephemeral GitHub-hosted machine."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
import tarfile
import time
import urllib.error
import urllib.parse
import urllib.request

ORG = "https://dev.azure.com/workinghaidoan2901"
PROJECT = ORG + "/FSCM"
PIPELINE_PATH = ".azure/pipelines/application-delivery.yaml"
# Microsoft release: https://github.com/microsoft/azure-pipelines-agent/releases/tag/v5.282.0
AGENT_VERSION = "5.282.0"
AGENT_URL = "https://download.agent.dev.azure.com/agent/5.282.0/vsts-agent-linux-x64-5.282.0.tar.gz"
AGENT_SHA256 = "d7a8f9cc0241dbd2d1b26b7ee225ca518fd07e62176aa04668ef1a90a9e41188"


def validate_source(sha, github_ref):
    if not re.fullmatch(r"[0-9a-f]{40}", sha or "") or github_ref != "refs/heads/develop":
        raise ValueError("Only an exact develop commit can use the alternate DEV agent.")


def worker_environment(environment):
    # The listener uses its own registered credentials; GitHub/PAT credentials never enter jobs or capabilities.
    return {key: value for key, value in environment.items()
            if not key.startswith(("GITHUB_", "ACTIONS_", "VSTS_AGENT_INPUT_"))
            and key not in {"AZURE_DEVOPS_PAT", "GH_TOKEN", "GITHUB_TOKEN"}}


class Azure:
    def __init__(self, token):
        if not token:
            raise ValueError("AZURE_DEVOPS_PAT is missing.")
        self.authorization = "Basic " + base64.b64encode((":" + token).encode()).decode()

    def request(self, path, method="GET", body=None, organization=False):
        root = ORG if organization else PROJECT
        separator = "&" if "?" in path else "?"
        version = "7.1-preview.1" if path.startswith("pipelines/") or "packages/agent" in path else "7.1"
        url = root + "/_apis/" + path + separator + "api-version=" + version
        request = urllib.request.Request(url, method=method,
            data=None if body is None else json.dumps(body).encode(),
            headers={"Authorization": self.authorization, "Content-Type": "application/json"})
        # Retry reads only: replaying a POST could queue a second build after a lost response.
        attempts = 6 if method == "GET" else 1
        for attempt in range(attempts):
            try:
                with urllib.request.urlopen(request, timeout=45) as response:
                    text = response.read().decode()
                    return json.loads(text) if text else None
            except urllib.error.HTTPError as error:
                error.close()
                if method == "DELETE" and error.code == 404:
                    return None
                transient = error.code in {429, 500, 502, 503, 504}
                if not transient or attempt + 1 == attempts:
                    # Do not emit response bodies or authenticated request headers.
                    raise RuntimeError(f"Azure {method} {path.split('?')[0]} returned HTTP {error.code}") from None
            except (urllib.error.URLError, TimeoutError, ConnectionError):
                if attempt + 1 == attempts:
                    raise RuntimeError(f"Azure {method} {path.split('?')[0]} connection failed") from None
            time.sleep(min(2 ** (attempt + 1), 30))


def read_timeline(azure, build):
    if build["status"] == "notStarted":
        return {}
    return azure.request(f"build/builds/{build['id']}/timeline") or {}


def save(path, state):
    path.write_text(json.dumps(state, indent=2))


def current_source(azure, sha):
    repository = azure.request("git/repositories/FSCM-Backend")
    refs = azure.request(f"git/repositories/{repository['id']}/refs?filter=heads%2Fdevelop")["value"]
    if not any(row["name"] == "refs/heads/develop" and row["objectId"] == sha for row in refs):
        raise RuntimeError("Azure develop differs from the validated GitHub commit; refusing deployment.")
    return repository


def safe_extract(archive, destination):
    # Agent packages contain executable helpers, but no path may escape this ephemeral directory.
    with tarfile.open(archive) as package:
        for member in package.getmembers():
            target = (destination / member.name).resolve()
            if not target.is_relative_to(destination.resolve()):
                raise ValueError("Unsafe agent archive path.")
        package.extractall(destination, filter="data")


def cleanup(azure, state, state_path):
    if not re.fullmatch(r"fscm-dev-[0-9]+-[0-9]+", state.get("poolName", "")):
        raise ValueError("Refusing cleanup of a non-task agent pool.")
    if state.get("queueId"):
        azure.request(f"distributedtask/queues/{state['queueId']}", "DELETE")
    if state.get("poolId"):
        pool = azure.request(f"distributedtask/pools/{state['poolId']}", organization=True)
        if pool["name"] != state["poolName"]:
            raise ValueError("Agent pool identity changed; cleanup stopped.")
        azure.request(f"distributedtask/pools/{state['poolId']}", "DELETE", organization=True)
    state["cleaned"] = True
    save(state_path, state)
    print("Removed owned DEV queue and agent pool.", flush=True)


def main(cleanup_only=False):
    sha = os.environ.get("SOURCE_SHA", "")
    validate_source(sha, os.environ.get("GITHUB_REF"))
    root = Path(os.environ["RUNNER_TEMP"]).resolve()
    state_path = root / "fscm-dev-agent-state.json"
    azure = Azure(os.environ.get("AZURE_DEVOPS_PAT"))
    if cleanup_only:
        if state_path.exists():
            state = json.loads(state_path.read_text())
            if not state.get("cleaned"):
                cleanup(azure, state, state_path)
        return
    name = "fscm-dev-" + os.environ["GITHUB_RUN_ID"] + "-" + os.environ["GITHUB_RUN_ATTEMPT"]
    if not re.fullmatch(r"fscm-dev-[0-9]+-[0-9]+", name):
        raise ValueError("Invalid ephemeral agent identity.")
    directory = root / name
    directory.mkdir()
    state = {"sourceSha": sha, "poolName": name, "directory": str(directory)}
    save(state_path, state)
    listener = None
    log = None
    configure_environment = worker_environment(os.environ)
    configure_environment["VSTS_AGENT_INPUT_TOKEN"] = os.environ["AZURE_DEVOPS_PAT"]
    configure_environment["VSO_AGENT_IGNORE"] = "VSTS_AGENT_INPUT_TOKEN,AZURE_DEVOPS_PAT,GH_TOKEN,GITHUB_TOKEN,ACTIONS_RUNTIME_TOKEN"
    try:
        repository = current_source(azure, sha)
        # Reuse the exact definition/service connection used by the prior DEV deployment.
        definition_id = azure.request("build/builds/216")["definition"]["id"]
        definition = azure.request(f"build/definitions/{definition_id}")
        if definition["repository"]["id"] != repository["id"] or definition["process"]["yamlFilename"].lstrip("/") != PIPELINE_PATH:
            raise ValueError("Unexpected Azure pipeline definition.")
        pool = azure.request("distributedtask/pools", "POST", {"name": name, "poolType": "automation", "autoProvision": False}, organization=True)
        state["poolId"] = pool["id"]; save(state_path, state)
        queue = azure.request("distributedtask/queues?authorizePipelines=false", "POST", {"name": name, "pool": {"id": pool["id"]}})
        state["queueId"] = queue["id"]; save(state_path, state)
        azure.request(f"pipelines/pipelinepermissions/queue/{queue['id']}", "PATCH", {"pipelines": [{"id": definition_id, "authorized": True}]})
        archive = directory / "agent.tar.gz"
        with urllib.request.urlopen(AGENT_URL, timeout=120) as response, archive.open("wb") as target:
            while block := response.read(1024 * 1024):
                target.write(block)
        if hashlib.sha256(archive.read_bytes()).hexdigest() != AGENT_SHA256:
            raise ValueError("Azure agent package checksum mismatch.")
        state["agentVersion"] = AGENT_VERSION; save(state_path, state)
        safe_extract(archive, directory)
        subprocess.run(["./config.sh", "--unattended", "--url", ORG, "--auth", "pat", "--pool", name,
                        "--agent", name, "--work", "_work"], cwd=directory, env=configure_environment, check=True)
        log = (directory / "listener.log").open("w")
        listener = subprocess.Popen(["./run.sh"], cwd=directory, env=worker_environment(os.environ),
                                    stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        current_source(azure, sha)
        build = azure.request("build/builds", "POST", {"definition": {"id": definition_id},
            "sourceBranch": "refs/heads/develop", "sourceVersion": sha, "templateParameters": {"devAgentPool": name}})
        state["buildId"] = build["id"]; save(state_path, state)
        print(f"DEV Azure build {build['id']} queued on owned pool {name} for {sha}.", flush=True)
        previous = None
        deadline = time.monotonic() + 75 * 60
        while time.monotonic() < deadline:
            if listener.poll() is not None:
                raise RuntimeError("Alternate agent exited before the DEV pipeline completed.")
            build = azure.request(f"build/builds/{state['buildId']}")
            timeline = read_timeline(azure, build)
            stages = [{"name": row["name"], "state": row["state"], "result": row.get("result")}
                      for row in timeline.get("records", []) if row["type"] == "Stage"]
            progress = {"buildId": build["id"], "status": build["status"], "result": build.get("result"), "stages": stages}
            if progress != previous:
                print(json.dumps(progress), flush=True); previous = progress
            if build["status"] == "completed":
                if build.get("result") == "succeeded":
                    current_source(azure, sha)
                state["result"] = build.get("result"); state["stages"] = stages; save(state_path, state)
                summary = os.environ.get("GITHUB_STEP_SUMMARY")
                if summary:
                    with open(summary, "a") as target:
                        target.write(f"DEV Azure build [{build['id']}]({PROJECT}/_build/results?buildId={build['id']}) at `{sha}`: {build.get('result')}\n")
                if build.get("result") != "succeeded":
                    raise RuntimeError("DEV Azure pipeline did not succeed.")
                return
            time.sleep(20)
        raise TimeoutError("DEV pipeline exceeded the alternate runner window.")
    finally:
        if listener and listener.poll() is None:
            os.killpg(listener.pid, signal.SIGINT)
            try:
                listener.wait(timeout=30)
            except subprocess.TimeoutExpired:
                os.killpg(listener.pid, signal.SIGTERM); listener.wait(timeout=15)
        if log:
            log.close()
        if (directory / "config.sh").exists():
            subprocess.run(["./config.sh", "remove", "--unattended", "--auth", "pat"], cwd=directory,
                           env=configure_environment, check=False, timeout=60)
        cleanup(azure, state, state_path)


if __name__ == "__main__":
    main("--cleanup" in sys.argv)
