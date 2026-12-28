"""Run local timing controls. A local case can never satisfy HTTPS acceptance."""
import argparse
from pathlib import Path

from run import attempt


def verify(row, before=False):
    case = row['scenario']
    trace = row['timing']
    raw = trace.get('transport')
    abort = trace.get('watchdog')
    op = trace['operation']
    expected = {'pending': 'native-still-pending', 'freeze': 'main-loop-gap',
                'normal': 'observed', 'cancel': 'cancelled-after-native',
                'missed': 'native-done-exchange-pending' if before else 'completed-after-native'}
    # isDone may precede event dispatch by a frame even without fault injection.
    if (case == 'normal' and op['pendingFrames'] == '1' and int(op['eventMs']) >= 0
            and int(op['doneMs']) >= 0):
        expected[case] = 'completed-after-native'
    events = [name for _, name in row['events']]
    if (row['pass'] or row['loopback'] != 29 or trace['sent']['count'] != '1'
            or trace['sent']['detached'] != str(case in ('missed', 'cancel'))
            or trace['begin']['scenario'] != case
            or events.count('received') != 1 or row['observation'] != expected[case]):
        raise ValueError(f'Unverified fixture or timing: {case}')
    if case == 'pending' or (case == 'missed' and before):
        if (not abort or row['exit'] != 1 or raw or trace['end']['ms'] < 15000
                or op['task'] != 'WaitingForActivation' or abort['released'] != '1'
                or abort['inFlight'] != '0' or abort['cancelled'] != 'True'):
            raise ValueError('Observer did not cancel and release one pending request')
        if case == 'pending' and 'sent' in events:
            raise ValueError('Silent fixture unexpectedly responded')
    else:
        if (abort or not raw or raw['released'] != '1' or trace['end']['inFlight'] != '0'
                or raw['main'] != 'True' or row['exit'] != int(case == 'freeze')):
            raise ValueError('Unexpected completion, release count or application exit')
        if case == 'cancel':
            if raw['cancelled'] != 'True' or op['task'] != 'Canceled':
                raise ValueError('Cancellation must win before recovery')
        elif raw['status'] != '200' or op['task'] != 'RanToCompletion':
            raise ValueError('Expected a successful HTTP response')
    if case != 'pending' and events.count('sent') != 1:
        raise ValueError('Missing server response')
    if case == 'freeze':
        sent = next(at for at, name in row['events'] if name == 'sent')
        if not (trace['freeze']['utc'] <= sent < raw['utc'] and raw['ms'] >= 15000):
            raise ValueError('No late response during main-thread stall')
    if case == 'missed' and (int(op['eventMs']) < 0 or int(op['pendingFrames']) < 1):
        raise ValueError('Missing independent completion witness')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--before', action='store_true', help='expect a missed event to hang on the old DLL')
    parser.add_argument('--rounds', type=int, choices=range(1, 6), default=1)
    args = parser.parse_args()
    dest = args.output.resolve()
    dest.mkdir(parents=True)
    errors = []
    for index in range(args.rounds):
        for case in ('missed', 'normal', 'cancel', 'pending', 'freeze'):
            folder = dest / f'{index+1}-{case}'
            row = attempt(args.build.resolve(), folder, 'example.org', scenario=case)
            print(folder.name, row['observation'], row['timing']['end'], flush=True)
            try:
                verify(row, args.before)
            except ValueError as exc:
                errors.append(f'{folder.name}: {exc}')
    if errors:
        raise SystemExit('\n'.join(errors))


if __name__ == '__main__':
    main()
