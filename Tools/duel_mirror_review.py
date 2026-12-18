"""Review AG mirror.csv against its individual round exports. No game or model needed."""
import argparse
import csv
import json
from pathlib import Path


def review(folder):
    with (folder / 'mirror.csv').open(encoding='utf-8-sig', newline='') as src:
        rows = list(csv.DictReader(src))
    by_script = {}
    for record in rows:
        mode, script = record.pop('mode'), record.pop('script')
        key = (mode, script)
        if key in by_script:
            raise ValueError(f'duplicate {key}')
        row = by_script[key] = {k: int(v) for k, v in record.items()}
        data = json.loads((folder / f'{mode}-{script}.json').read_text(encoding='utf-8-sig'))
        def check(valid, msg):
            if not valid:
                raise ValueError(f'{key} {msg}')
        check(data['validationRun'] and data['step'] == row['steps'], 'wrong round')
        if mode == 'before':
            continue
        s = data['mirror']
        for name in ('playerOpeners', 'demonOpeners', 'demonStarts', 'firstPlayer', 'lastPlayer', 'firstDemon', 'lastDemon'):
            check(s[name if name.endswith(('Starts','Openers')) else name+'Step'] == row[name], name)
        check(row['demonOpeners'] <= row['playerOpeners'], 'excess openers')
        check(not (row['lateStarts'] or row['lateChase']), 'late pursuit')
        if script in ('idle','guard','retreat','circle','approach'):
            check(not (row['playerOpeners'] or row['demonStarts'] or row['damageTaken'] or row['requests']), 'ceasefire')
            check(row['chaseSteps'] == 0, 'chase')
        else:
            check(0 < row['firstPlayer'] < row['firstDemon'], 'response order')
        if script == 'single':
            check(row['playerOpeners'] == row['demonStarts'] == 1, 'single reply')
        if mode == 'live':
            events = data['llm']
            requests = [e for e in events if e['kind'] == 'request']
            check(len(requests) == row['requests'] and row['selected'] > 0, 'missing inference')
            check(sum(e['kind']=='selected' for e in events)==row['selected'], 'selection count')
            active = False
            pauses = 0
            for e in events:
                if e['kind'] == 'mirror_open':
                    active = True
                if e['kind'] == 'mirror_pause':
                    active = False
                    pauses += 1
                if e['kind'] == 'request':
                    check(active and e['step'] >= row['firstPlayer'], 'idle request')
                    sent = json.loads(e['modelContext'])['mirror']
                    full = json.loads(e['contextJson'])['mirror']
                    check(sent['openers'] == full['playerOpeners'] > 0, 'missing evidence')
                    check(all(sent[k] == full[k] for k in ('gapMs','chainLimit')), 'wrong rhythm')
            check(pauses == 2 and not active, 'disengagement')
    modes = {m for m,_ in by_script}
    if modes == {'live'} and len(rows) == 1:
        print('live', by_script['live', 'resume'])
        return
    if modes != {'before','adaptive','planner'} or len(rows) != 30:
        raise ValueError('incomplete local comparison')
    for mode in ('before','adaptive','planner'):
        quiet = [by_script[mode, name] for name in ('idle','guard','retreat','circle','approach')]
        print(mode, 'quiet totals:', {k:sum(r[k] for r in quiet) for k in ('demonOpeners','demonStarts','damageTaken')})
        print('  replies:', {k:by_script[mode,k]['demonOpeners'] for k in ('single','burst','slow','chain','resume')})


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folders', type=Path, nargs='+')
    for directory in parser.parse_args().folders:
        review(directory)
