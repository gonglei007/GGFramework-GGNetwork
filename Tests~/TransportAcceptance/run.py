"""Run Transport's Windows Player once per trial. Each trial has a fresh loopback fixture."""
import argparse
import hashlib
import json
import os
import re
from pathlib import Path
import subprocess
import time

HERE = Path(__file__).resolve().parent
HOSTS = ('example.com', 'example.org')
FIELDS = ('response_code', 'time_namelookup', 'time_connect', 'time_appconnect',
          'time_starttransfer', 'time_total', 'proxy_used', 'ssl_verify_result')


def environment(host, legacy_no_proxy):
    env = os.environ.copy()
    bypass = [env.get('NO_PROXY', ''), 'localhost', '127.0.0.1']
    if legacy_no_proxy:
        bypass.append(host)
    env['NO_PROXY'] = ','.join(filter(None, bypass))
    return env


def spawn(command, env):
    return subprocess.Popen(command, env=env, creationflags=subprocess.CREATE_NO_WINDOW)


def read_timing(file):
    records = {}
    for line in file.read_text().splitlines():
        ms, utc, event, *tokens = line.split()
        fields = dict(token.split('=', 1) for token in tokens)
        records[event] = dict(ms=int(ms), utc=int(utc), **fields)
    return records


def control(url, env, work):
    # Keep curl out of the Player process. Never capture headers, addresses or proxy credentials.
    fmt = ' '.join('%{' + key + '}' for key in FIELDS)
    start = time.time_ns() // 1000000
    proc = subprocess.run(['curl.exe', '-q', '--http1.1', '-sS', '--max-time', '12',
                           '-o', os.devnull, '-w', fmt, url], capture_output=True, timeout=20, env=env)
    values = proc.stdout.decode('ascii').split()
    if len(values) != len(FIELDS):
        raise RuntimeError('Need curl with proxy_used and timing fields')
    result = dict(zip(FIELDS, values), start=start, exit=proc.returncode)
    (work/'curl.json').write_text(json.dumps(result))
    return result


def valid_transport(row):
    trace = row['timing']
    raw = trace.get('transport', {})
    return (row['loopback'] == 29 and trace.get('sent', {}).get('count') == '1'
            and raw.get('valid') == 'True' and raw.get('status') == '200'
            and raw.get('result') == 'Success' and raw.get('main') == 'True'
            and raw.get('released') == '1' and raw.get('cancelled') == 'False'
            and 0 <= raw.get('ms', -1) < 15000
            and trace.get('end', {}).get('inFlight') == '0' and 'watchdog' not in trace)


def curl_phase(probe):
    # These are curl milestones, never a claim about the phase of a different request.
    if not probe:
        return 'not-measured'
    if probe['exit'] == 0:
        return 'response'
    if not float(probe['time_connect']):
        return 'before-connect'
    if not float(probe['time_appconnect']):
        return 'proxy-or-tls' if probe['proxy_used'] == '1' else 'tls'
    return 'after-tls'


def observation(trace):
    # Timestamp the exact operation. A second request can never establish its state.
    op = trace.get('operation')
    raw = trace.get('transport')
    deadline = 'watchdog' in trace or (raw is not None and raw['ms'] >= 15000)
    if not op or 'worker' not in trace or 'end' not in trace:
        return 'observer-deadline' if deadline else 'no-operation-sample'
    gap = int(trace['end']['maxFrameGapMs'])
    worker = trace['worker']
    age, tick = int(worker['maxPollAgeMs']), int(worker['maxTickMs'])
    if deadline and gap >= 1000 and age >= 1000 and tick < 500:
        return 'main-loop-gap'
    if int(op['pendingFrames']) > 0:
        if deadline:
            return 'native-done-exchange-pending'
        if raw and raw['cancelled'] == 'True':
            return 'cancelled-after-native'
        return 'completed-after-native'
    if deadline:
        if ('watchdog' in trace and int(op['doneMs']) < 0 and int(op['eventMs']) < 0
                and gap < 1000 and tick < 500 and int(worker.get('ticks', 0)) > 0):
            return 'native-still-pending'
        return 'observer-deadline'
    return 'observed'


def classify(row):
    # Never substitute either reference client for the request under test.
    trace = row['timing']
    if row['loopback'] != 29:
        return 'loopback-incomplete'
    if 'watchdog' in trace or trace.get('transport', {}).get('ms', 0) >= 15000:
        return observation(trace)
    if row['pass']:
        return 'transport-passed'
    raw, native = trace.get('transport', {}), trace.get('native', {})
    if raw.get('result') == 'ConnectionError' and not native and row.get('curl', {}).get('exit') in (28, 35):
        return 'transport-and-curl-connection-errors'
    if not raw or not native:
        return 'inconclusive'
    if raw.get('result') == native.get('result') == 'ConnectionError':
        if row.get('curl', {}).get('exit') == 28:
            return 'both-unity-connection-errors-and-curl-timeout'
        return 'both-unity-connection-errors'
    if native.get('status') == '200' and native.get('marker') == 'True':
        return 'investigate-transport'
    return 'inconclusive'


def attempt(build, work, host, legacy_no_proxy=False, paired=False, with_curl=False, scenario=None):
    exe = build/'player/TransportAcceptance.exe'
    data = work/'data'
    data.mkdir(parents=True)
    env = environment(host, legacy_no_proxy)
    url = 'https://' + host + '/'
    port = work/'port.txt'
    report = work/'result.txt'
    timing = data/'timing.txt'
    server = spawn(['node', HERE/'server.mjs', port], env)
    player = None
    row = dict(host=host, legacy_no_proxy=legacy_no_proxy, paired=paired)
    try:
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline and server.poll() is None:
            if port.exists() and port.stat().st_size:
                break
            time.sleep(.05)
        number = int(port.read_text())
        args = [exe, '-batchmode', '-nographics', '-logFile', work/'player.log',
                '--transport-report', report, '--transport-url', f'http://127.0.0.1:{number}',
                '--transport-https', url, '--transport-data', data]
        if paired:
            args.append('--paired')
        if scenario:
            if paired or with_curl:
                raise ValueError('Use a separate process for loopback observations')
            args.extend(['--observe', scenario])
        player = spawn(args, env)
        row["playerStartUtcMs"] = time.time_ns() // 1000000
        until = time.monotonic() + 60
        if paired or with_curl:
            while player.poll() is None and not timing.exists() and time.monotonic() < until:
                time.sleep(.01)
            if timing.exists():
                row['curl'] = control(url, env, work)
        row['exit'] = player.wait(timeout=max(0, until-time.monotonic()))
    finally:
        for child in (server, player):
            if child is not None and child.poll() is None:
                child.kill()
                child.wait()
    row['timing'] = read_timing(timing) if timing.exists() else {}
    lines = report.read_text(encoding='utf-8-sig').splitlines() if report.exists() else []
    loopback = data/'loopback.txt'
    completed = loopback.read_text(encoding='utf-8-sig').splitlines() if loopback.exists() else []
    row['loopback'] = len(completed)
    row['pass'] = (row['exit'] == 0 and len(lines) == 34 and lines[:3] ==
                   ['result=PASS', 'status=complete', 'checks=30'] and lines[4:-1] == completed
                   and valid_transport(row))
    row['observation'] = observation(row['timing'])
    row['diagnosis'] = classify(row)
    if scenario:
        row['scenario'] = scenario
        row['diagnosis'] = row['observation']
        row['events'] = [[int(at), name] for at, name in
                         (line.split() for line in (work/'port.txt.events').read_text().splitlines())]
    row['curlPhase'] = curl_phase(row.get('curl'))
    row['report'] = hashlib.sha256(report.read_bytes()).hexdigest() if lines else None
    # The earlier 1 s loopback timeout is intentional. Do not export raw networking logs.
    log = (work/'player.log').read_text(errors='replace')
    row['unityCurlCodes'] = [int(c) for c in re.findall(r'^Curl error (\d+):', log, re.M)]
    (work/'sample.json').write_text(json.dumps(row, indent=2))
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--host', choices=HOSTS, default='example.org')
    parser.add_argument('--rounds', type=int, choices=range(1, 11), default=1)
    parser.add_argument('--curl', action='store_true', help='independent curl alongside Transport only')
    parser.add_argument('--paired', action='store_true', help='also run native UnityWebRequest and curl')
    parser.add_argument('--legacy-no-proxy', action='store_true', help='reproduce the old NO_PROXY override')
    args = parser.parse_args()
    dest = args.output.resolve()
    dest.mkdir(parents=True)
    passed = 0
    for index in range(args.rounds):
        record = attempt(args.build.resolve(), dest/str(index+1), args.host, args.legacy_no_proxy, args.paired, args.curl)
        print(index + 1, record['diagnosis'], record['curlPhase'], record['timing'].get('transport'), flush=True)
        passed += int(record['pass'])
    if passed != args.rounds:
        raise SystemExit(f'Failed {args.rounds - passed} of {args.rounds} Transport runs')


if __name__ == '__main__':
    main()
