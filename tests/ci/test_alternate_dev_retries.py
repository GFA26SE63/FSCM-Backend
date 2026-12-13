import importlib.util
import io
from pathlib import Path
import unittest
from unittest.mock import patch
import urllib.error

spec = importlib.util.spec_from_file_location('agent_retry', Path(__file__).parents[2] / 'scripts/alternate_dev_agent.py')
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)


def http_error(code):
    return urllib.error.HTTPError('https://example.invalid', code, 'temporary', {}, io.BytesIO(b'sensitive-body'))


class AlternateDevRetryTests(unittest.TestCase):
    def test_transient_status_reads_recover_without_abandoning_the_agent(self):
        with patch.object(agent.urllib.request, 'urlopen', side_effect=[http_error(503), http_error(502), io.BytesIO(b'{"status":"inProgress"}')]) as call, patch.object(agent.time, 'sleep') as sleep:
            self.assertEqual({'status': 'inProgress'}, agent.Azure('test-only').request('build/builds/230'))
            self.assertEqual(3, call.call_count)
            self.assertEqual([2, 4], [c.args[0] for c in sleep.call_args_list])

    def test_connection_timeout_on_read_is_retried(self):
        with patch.object(agent.urllib.request, 'urlopen', side_effect=[urllib.error.URLError('private-detail'), io.BytesIO(b'{}')]) as call, patch.object(agent.time, 'sleep'):
            self.assertEqual({}, agent.Azure('test-only').request('build/builds/230/timeline'))
            self.assertEqual(2, call.call_count)

    def test_retry_budget_is_bounded_and_does_not_expose_response_bodies(self):
        with patch.object(agent.urllib.request, 'urlopen', side_effect=http_error(503)) as call, patch.object(agent.time, 'sleep'):
            with self.assertRaisesRegex(RuntimeError, 'returned HTTP 503') as error:
                agent.Azure('test-only').request('build/builds/230')
            self.assertEqual(6, call.call_count)
            self.assertNotIn('sensitive-body', str(error.exception))

    def test_build_queue_mutation_is_never_replayed_automatically(self):
        with patch.object(agent.urllib.request, 'urlopen', side_effect=http_error(503)) as call, patch.object(agent.time, 'sleep') as sleep:
            with self.assertRaises(RuntimeError):
                agent.Azure('test-only').request('build/builds', 'POST', {'definition': {'id': 1}})
            self.assertEqual(1, call.call_count)
            sleep.assert_not_called()

    def test_permission_failure_is_not_retried(self):
        with patch.object(agent.urllib.request, 'urlopen', side_effect=http_error(403)) as call, patch.object(agent.time, 'sleep') as sleep:
            with self.assertRaisesRegex(RuntimeError, 'returned HTTP 403'):
                agent.Azure('test-only').request('build/builds/230')
            self.assertEqual(1, call.call_count)
            sleep.assert_not_called()
