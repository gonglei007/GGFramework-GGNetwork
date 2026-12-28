"""Negative control. Accept TCP locally but never answer. No certificate overrides."""
import argparse
import json
from pathlib import Path
import socketserver
import threading
import time

from run import attempt


class Silent(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.settimeout(25)
        if self.request.recv(1):
            self.server.arrivals.append(time.time_ns() // 1000000)
            self.server.stop.wait(25)


def verify(build, dest, paired):
    with socketserver.ThreadingTCPServer(('127.0.0.1', 0), Silent) as local:
        local.stop = threading.Event()
        local.arrivals = []
        thread = threading.Thread(target=local.serve_forever, daemon=True)
        thread.start()
        try:
            result = attempt(build, dest, '127.0.0.1:' + str(local.server_address[1]), paired=paired)
        finally:
            local.stop.set()
            local.shutdown()
            thread.join()
    timing = result['timing']
    raw = timing['transport']
    arrived = sorted(t - timing['begin']['utc'] for t in local.arrivals)
    (dest/'arrivals.json').write_text(json.dumps(arrived))
    if not (result['loopback'] == 29 and not result['pass'] and result['exit'] == 1
            and timing['sent']['count'] == '1' and timing['end']['inFlight'] == '0'
            and raw['result'] == 'ConnectionError' and raw['status'] == '0'
            and raw['cancelled'] == 'False' and raw['released'] == '1' and raw['main'] == 'True'
            and 11000 <= raw['ms'] < 15000):
        raise RuntimeError('Expected a failed gate and one released Transport request')
    if paired:
        # Native Unity and Transport may wait for the same connection. curl runs separately.
        native = timing['native']
        if not (len(arrived) in (2, 3) and native['result'] == 'ConnectionError'
                and native['status'] == '0' and 11000 <= native['ms'] < 15000
                and result['curl']['exit'] == 28 and result['curl']['proxy_used'] == '0'
                and float(result['curl']['time_connect']) > 0):
            raise RuntimeError('Expected both controls to report the local timeout')
    elif len(arrived) != 1:
        raise RuntimeError('Expected exactly one independent Transport connection')
    print(dest.name, 'expected rejection. Arrival offsets (ms):', arrived, 'Transport:', raw['ms'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('build', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    root = args.output.resolve()
    root.mkdir(parents=True)
    verify(args.build.resolve(), root/'solo', False)
    verify(args.build.resolve(), root/'paired', True)
