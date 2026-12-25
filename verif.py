"""Controle independant : compare les .mpcpattern et .mid produits avec la lecture Python des .mxgrp.
Usage : python verif.py <dossier Groups Maschine> <dossier des .xpm> <dossier de sortie>"""
import collections
import glob
import json
import os
import re
import sys
from mxgrp import Group, warp


def vl(d, i):
    v = 0
    while True:
        b = d[i]; i += 1; v = v << 7 | b & 127
        if b < 128:
            return v, i


def smf(path):
    """[(nom, programme, canal, [(temps, note, velocite, duree)])], tempo"""
    d = open(path, 'rb').read()
    assert d[:4] == b'MThd' and d[12:14] == b'\x03\xc0'
    i, out, tempo = 14, [], None
    n = int.from_bytes(d[10:12], 'big')
    for _ in range(n):
        assert d[i:i + 4] == b'MTrk', path
        j, e = i + 8, i + 8 + int.from_bytes(d[i + 4:i + 8], 'big')
        t, name, prog, ch, notes, on, end = 0, '', None, None, [], {}, False
        while j < e:
            assert not end
            dt, j = vl(d, j); t += dt; s = d[j]; j += 1
            if s == 0xff:
                ty = d[j]; ln, j = vl(d, j + 1); x = d[j:j + ln]; j += ln
                if ty == 3: name = x.rstrip(b'\0').decode()
                if ty == 0x51: tempo = 6e7 / int.from_bytes(x, 'big')
                if ty == 0x2f: end = True
                if x[:3] == b'Ga\x10': prog = x[x.index(b'\x10\x7f@') + 4:].decode()
                if x[:3] == b'Ga\x11':
                    assert len(x) == 20
                    notes.append((t, x[4], x[5], x[10] | x[11] << 7 | x[12] << 14 | x[13] << 21))
            else:
                ch = s & 15; a, b = d[j], d[j + 1]; j += 2
                if s >> 4 == 9:
                    assert a not in on; on[a] = (t, b)
                else:
                    q = on.pop(a); notes.append((q[0], a, q[1], t - q[0]))
        assert end and j == e and not on
        out.append((name, prog, ch, sorted(notes)))
        i = e
    assert i == len(d)
    return out, tempo


def pattern(path):
    p = json.load(open(path, encoding='utf8'))['pattern']
    assert p['length'] == 2 ** 63 - 1 and all(e['type'] == 2 and 0 <= e['1'] <= 127 and 0 < e['2'] <= 1 and e['len'] > 0 for e in p['events']), path
    return [(e['time'], e['1'], round(e['2'] * 127), e['len']) for e in p['events']]


groups, kits, out = sys.argv[1:4]
bad = tot = files = 0
norm = lambda s: re.sub(r'\W', '', s.lower())
for f in sorted(glob.glob(os.path.join(groups, '**', '*.mxgrp'), recursive=True)):
    b = re.sub(' Kit$', '', os.path.basename(f)[:-6])
    k = os.path.join(kits, 'Kit-' + b + '.xpm')
    if not os.path.exists(k):
        print('kit absent, ignore :', b)
        continue
    x = open(os.path.join(kits, 'Kit-' + b + '.xpm'), encoding='utf8').read()
    pn = dict(re.findall(r'<PadNote number="(\d+)">\s*<Note>(\d+)', x))
    where = collections.defaultdict(set)
    for m in re.finditer(r'<Instrument number="(\d+)">(.*?)</Instrument>', x, re.S):
        s = re.search(r'<SampleName>([^<]+)</SampleName>', m[2])
        if s: where[norm(s[1])].add(int(pn[m[1]]))
    try:
        g = Group(f)
    except ValueError as e:
        print('non lu par mxgrp.py :', b, e)
        continue
    if g.swing and not g.cycle:
        g.patterns = [p._replace(notes={k: [n._replace(time=warp(n.time, g.swing), length=max(1, warp(n.time + n.length, g.swing) - warp(n.time, g.swing))) for n in l] for k, l in p.notes.items()}) for p in g.patterns]
    seen = collections.Counter()
    for p in g.patterns:
        if not any(p.notes.values()): continue
        name = 'Kit-%s %s' % (b, p.name.strip()); seen[name] += 1
        if seen[name] > 1: name += ' (%d)' % seen[name]
        s = [pattern(q) for q in glob.glob(glob.escape(os.path.join(out, name)) + '.mpcpattern') + glob.glob(glob.escape(os.path.join(out, name)) + ' - *.mpcpattern')]; m, bpm = smf(os.path.join(out, 'MIDI', name + '.mid')); files += 1
        want = re.search(r'(\d+) Bpm', p.name); want = float(want[1]) if want else bpm
        got = collections.Counter(n for t in s for n in t); n0 = sum(got.values())
        src = [(k, n) for k, l in p.notes.items() for n in l if n.time < p.length]; tot += len(src)
        err = []
        if abs(bpm - want) > .01: err.append('tempo')
        if n0 != len(src): err.append('nombre %d/%d' % (n0, len(src)))
        src.sort(key=lambda x: len(g.sounds[x[0]].zones) != 1)      # pads connus d'abord
        for k, n in src:
            z = [q for q in g.sounds[k].zones if 'untitled%20' not in q[0]]
            ok = where.get(norm(z[0][0]), set()) if z else set()
            cand = [(n.time, q, n.velocity, n.length) for q in ({n.note} | ok | (set() if ok else set(range(128))))]
            hit = next((c for c in cand if c[1] in ok and got[c]), None) or next((c for c in cand if got[c]), None)
            if hit: got[hit] -= 1
            else: err.append('note %s' % (n,))
        if sum(+got[c] for c in got): err.append('notes en trop')
        if {n[0] for q in s for n in q} != {n[0] for q in m for n in q[3]}: err.append('positions midi')
        if err: bad += 1; print(name, err[:4])
print(files, 'patterns,', tot, 'notes,', bad, 'ecarts')
