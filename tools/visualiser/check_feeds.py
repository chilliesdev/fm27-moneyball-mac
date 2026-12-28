"""Cross-check the native projected XI against individual, combined and menu bindings."""
import csv
import re
import sys
from collections import Counter, defaultdict
from audit import rows
from jobs import mask
from validate import DUTIES, require


def number(text, name=''):
    match = re.search(name + r'DynamicNumber=(\d+)', text)
    return int(match[1]) if match else None


def players(text):
    answer = {}
    for row in text.split(' | '):
        match = re.search(r'Player=person (\d+)', row)
        if match:
            index = number(row, 'TeamSelectionIndex=')
            require(index not in answer, 'duplicate index')
            answer[index] = (int(match[1]), row)
    return answer


def check(source, raw, dest):
    feed = defaultdict(dict)
    for line in open(raw):
        club, key, data = line.rstrip().split('\t', 2)
        require(key not in feed[club], 'duplicate feed')
        feed[club][key] = data
    stats = Counter()
    records = [['Team', 'Club', 'Player', 'Index', 'State', 'Raw', 'Combined', 'Separate',
                'Role', 'Position', 'Menu', 'Matches active tactic', 'Offered in active menu at same position']]
    for (club, view), row in rows(source).items():
        if view != 'Projected':
            continue
        data = feed[club]
        combined = players(data['ProjectedLineup.TacticalPositionsCombined'])
        live = players(data.get('Tactic.TacticalPositionsCombined', ''))
        stats['teams'] += 1
        stats['past return ' + data.get('pastOOP', 'null')] += 1
        if data.get('pastOOP') == 'Boolean=False':
            stats['absent defensive starters returned'] += data['past False'].count('MatchWasSubbedOn=Boolean=False')
            def summary(state):
                return [(re.search(r'Player=person (\d+)', v)[1], number(v, 'Position='))
                        for v in data['TeamReportLastTactic ' + state].split(' | ')]
            stats['same 11 attacking slots repeated'] += int(len(summary('True')) == 11 and summary('True') == summary('False'))
        for side, state in enumerate(('True', 'False')):
            prefix = 'OOP' if side else 'IP'
            separate = players(data['ProjectedLineup.TacticalPositions ' + state])
            for i, (pid, assignment) in enumerate(zip(row[14].split(), row[12+side].split())):
                pos, role = mask(assignment, side)
                def match(values, name):
                    if i not in values:
                        return False
                    identity, fields = values[i]
                    slot = number(fields, name+'Position=')
                    code = number(fields, (name+'Role=' if name else 'PositionRole='))
                    return identity == int(pid) and pos == slot and code is not None and (code & ~DUTIES) == role
                key = ' ' + state + ' ' + str(i)
                by_role = number(data.get('PositionRole' + key, ''))
                by_position = players(data.get('PositionFromTeamSelectionIndex' + key, ''))
                available = {int(n) & ~DUTIES for n in re.findall(r'DynamicNumber=(\d+)', data.get('PositionAvailableRoles' + key, ''))}
                checks = [match(combined, prefix), match(separate, ''),
                          by_role is not None and (by_role & ~DUTIES) == role, match(by_position, '')]
                flag = row[20].split()[i][side]
                menu = 'missing' if not available else 'yes' if role in available else 'conflict'
                require(menu == ('conflict' if flag == 'X' else 'yes'), (club, i, key, menu))
                active = match(live, prefix)
                active_options = {int(n) & ~DUTIES for n in re.findall(r'DynamicNumber=(\d+)', data.get('activeMenu' + key, ''))}
                same_slot = i in live and number(live[i][1], prefix+'Position=') == pos
                offered = (role in active_options) if same_slot and active_options else None
                records.append([club, row[3], pid, i, prefix, assignment, *checks, menu, active, offered])
                for k, ok in zip(records[0][6:10], checks):
                    stats[k] += int(ok)
                stats[prefix+' '+menu] += 1
                if flag == 'X':
                    stats['conflict and active menu for same slot'] += int(offered is not None)
                    stats['accepted by alternate menu'] += int(offered is True)
                    stats['conflict matches active'] += int(active)
                    stats['conflict supported by all four'] += int(all(checks))
    with open(dest, 'w') as target:
        csv.writer(target).writerows(records)
    print(dict(stats))


if __name__ == '__main__':
    check(*sys.argv[1:])
