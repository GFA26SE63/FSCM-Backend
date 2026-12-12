import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("agent", Path(__file__).parents[2] / "scripts/alternate_dev_agent.py")
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)

class AlternateDevAgentTests(unittest.TestCase):
    def test_requires_exact_develop_source(self):
        agent.validate_source("a" * 40, "refs/heads/develop")
        for sha, ref in [("a" * 40, "refs/heads/main"), ("a" * 40, "refs/heads/staging"), ("main", "refs/heads/develop"), ("a" * 39, "refs/heads/develop")]:
            with self.assertRaises(ValueError):
                agent.validate_source(sha, ref)

    def test_worker_does_not_inherit_or_advertise_parent_credentials(self):
        environment = {"PATH": "/usr/bin", "HOME": "/home/runner", "AZURE_DEVOPS_PAT": "secret", "GH_TOKEN": "secret", "ACTIONS_RUNTIME_TOKEN": "secret", "GITHUB_TOKEN": "secret", "VSTS_AGENT_INPUT_TOKEN": "secret"}
        self.assertEqual({"PATH": "/usr/bin", "HOME": "/home/runner"}, agent.worker_environment(environment))

    def test_pending_build_does_not_query_an_uncreated_timeline(self):
        class PendingAzure:
            def request(self, path):
                raise AssertionError("A pending build has no timeline yet")
        self.assertEqual({}, agent.read_timeline(PendingAzure(), {"id": 219, "status": "notStarted"}))

    def test_empty_initial_timeline_is_retried_as_pending(self):
        class StartingAzure:
            def request(self, path):
                return None
        self.assertEqual({}, agent.read_timeline(StartingAzure(), {"id": 219, "status": "inProgress"}))

    def test_cleanup_cannot_target_an_existing_pool(self):
        with self.assertRaises(ValueError):
            agent.cleanup(None, {"poolName": "Default", "poolId": 1}, None)

if __name__ == "__main__":
    unittest.main()
