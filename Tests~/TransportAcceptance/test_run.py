import os
import unittest
from unittest.mock import patch

from run import observation, classify, curl_phase, environment, valid_transport


class TransportChecks(unittest.TestCase):
    def setUp(self):
        self.row = {
            'loopback': 29, 'pass': False,
            'timing': {
                'sent': {'count': '1'},
                'transport': dict(ms=120, result='Success', valid='True', status='200',
                                  main='True', released='1', cancelled='False'),
                'native': dict(status='200', marker='True', result='Success'),
                'end': {'inFlight': '0'},
            },
        }

    @patch.dict(os.environ, {'NO_PROXY': 'intranet', 'HTTPS_PROXY': 'http://localhost:8080'}, clear=True)
    def test_inherit_routing_except_loopback(self):
        env = environment('example.com', False)
        self.assertEqual(env['NO_PROXY'], 'intranet,localhost,127.0.0.1')
        self.assertEqual(env['HTTPS_PROXY'], os.environ['HTTPS_PROXY'])
        self.assertIn('example.com', environment('example.com', True)['NO_PROXY'])
        self.assertEqual(os.environ['NO_PROXY'], 'intranet')

    def test_no_reference_substitution(self):
        self.assertTrue(valid_transport(self.row))
        self.row['timing']['transport'].update(result='ConnectionError', status='0')
        self.assertFalse(valid_transport(self.row))
        self.assertEqual(classify(self.row), 'investigate-transport')

    def test_shared_failure_does_not_prove_which_hop_failed(self):
        for key in ['native', 'transport']:
            self.row['timing'][key].update(result='ConnectionError', status='0')
        self.assertEqual(classify(self.row), 'both-unity-connection-errors')
        self.row['curl'] = {'exit': 28}
        self.assertEqual(classify(self.row), 'both-unity-connection-errors-and-curl-timeout')

    def test_deadline_is_not_a_connection_error(self):
        self.row['timing']['transport']['ms'] = 15000
        self.assertFalse(valid_transport(self.row))
        self.row['timing']['watchdog'] = {}
        self.assertEqual(classify(self.row), 'observer-deadline')

    def test_same_request_deadline_evidence(self):
        trace = self.row['timing']
        del trace['transport']
        trace['watchdog'] = {}
        trace['end']['maxFrameGapMs'] = '5'
        trace['worker'] = dict(maxPollAgeMs='4', maxTickMs='52', ticks='270')
        trace['operation'] = dict(doneMs='-1', eventMs='-1', pendingFrames='0')
        self.assertEqual(classify(self.row), 'native-still-pending')
        trace['operation'].update(eventMs='460')
        self.assertEqual(classify(self.row), 'observer-deadline')
        trace['operation'].update(doneMs='461', pendingFrames='200')
        self.assertEqual(classify(self.row), 'native-done-exchange-pending')

    def test_late_success_requires_independent_heartbeat(self):
        trace = self.row['timing']
        trace['transport']['ms'] = 15600
        trace['end']['maxFrameGapMs'] = '15500'
        trace['worker'] = dict(maxPollAgeMs='15480', maxTickMs='15490')
        trace['operation'] = dict(doneMs='15600', eventMs='15600', pendingFrames='0')
        self.assertFalse(valid_transport(self.row))
        self.assertEqual(classify(self.row), 'observer-deadline')
        trace['worker']['maxTickMs'] = '51'
        self.assertEqual(classify(self.row), 'main-loop-gap')

    def test_completion_lag_is_not_a_timeout(self):
        trace = self.row['timing']
        trace['end']['maxFrameGapMs'] = '5'
        trace['worker'] = dict(maxPollAgeMs='2', maxTickMs='51')
        trace['operation'] = dict(doneMs='119', eventMs='120', pendingFrames='1')
        self.assertEqual(observation(trace), 'completed-after-native')
        trace['transport']['cancelled'] = 'True'
        self.assertEqual(observation(trace), 'cancelled-after-native')
        self.assertFalse(valid_transport(self.row))

    def test_missing_local_results_or_cleanup(self):
        self.row['loopback'] = 28
        self.assertFalse(valid_transport(self.row))
        self.assertEqual(classify(self.row), 'loopback-incomplete')
        self.row['loopback'] = 29
        self.row['timing']['transport']['released'] = '0'
        self.assertFalse(valid_transport(self.row))

    def test_independent_control_and_proxy_stage(self):
        del self.row['timing']['native']
        self.row['timing']['transport'].update(result='ConnectionError', status='0')
        curl = dict(exit=28, time_connect='0.0007', time_appconnect='0.0', proxy_used='1')
        self.row['curl'] = curl
        self.assertEqual(curl_phase(curl), 'proxy-or-tls')
        self.assertEqual(classify(self.row), 'transport-and-curl-connection-errors')
        curl['exit'] = 0
        self.assertEqual(classify(self.row), 'inconclusive')
        self.assertFalse(valid_transport(self.row))

    def test_single_send_and_no_leaks(self):
        self.row['timing']['sent']['count'] = '2'
        self.assertFalse(valid_transport(self.row))
        self.row['timing']['sent']['count'] = '1'
        self.row['timing']['end']['inFlight'] = '1'
        self.assertFalse(valid_transport(self.row))


if __name__ == '__main__':
    unittest.main()
