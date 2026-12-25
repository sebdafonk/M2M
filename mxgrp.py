"""Lecteur de reference des patterns Maschine 2 (.mxgrp), pour controler l'utilitaire.

Archive Boost "portable binary" : chaque entier est precede de sa taille en octets
(0 = zero, >= 0xf8 = negatif). Temps en 1/960 de noire.
"""
import os
import re
import struct
import sys
from collections import namedtuple

Note = namedtuple('Note', 'time length note velocity')
Sound = namedtuple('Sound', 'name zones')            # zones : [(sample, racine, bas, haut)]
Pattern = namedtuple('Pattern', 'name length notes')  # notes : {no du son: [Note]}
NI = b'NI::MASCHINE::DATA::'
ID = rb'(?:\x01\x01\x00)?(?:\x01.|\x02..|\x03...)'
INT = rb'(?:\x00|\x01.|\x02..|\x03...|\x04....)'
HEAD = re.compile(rb'(?=(\x00|\x01[\x01-\x78].{1,120}?)' + rb'(?:(?:' + ID + rb'){4}\x00|(?:' + ID + rb'){3})(' + INT + rb')(' + INT + rb')'
                  + INT + rb'\x00\x00' + ID + rb'(?:.{4,20}?\xff\x01\xff\x01|' + INT + rb'\x01\x01' + ID + rb'))', re.S)
NEAR = re.compile(rb'(?=(\x00|\x01[\x01-\x78].{1,120}?)' + rb'(?:(?:' + ID + rb'){4}\x00|(?:' + ID + rb'){3})(' + INT + rb')(' + INT + rb')'
                  + INT + rb'\x00\x00' + ID + rb'.{4,20}?\xff\x01\xff\x01)', re.S)
TAIL = re.compile(rb'(?:\xff\x01|\x01[\x01-\xff](?:' + ID + rb'))(?=\x00{0,6}\x01[\x02-\x40]\x00)', re.S)
NAME = re.compile(rb'(?=\x01([\x01-\x78])([\x20-\x7e\x80-\xff]{1,120}?)(?:' + ID + rb'){3,4}\x00??(....)\3....\x00\x00)', re.S)
WAV = re.compile(rb'\x01(.)([^\x00-\x1f]{1,250}?\.(?:wav|aiff?))', re.S | re.I)
PARAM = re.compile(rb'(?:' + ID + rb'){2,4}\x00?(' + INT + rb')(' + INT + rb')' + INT + rb'\x00\x00', re.S)

SWING = rb'(?:' + ID + rb'){3,4}\x00??(....)\1....\x00{2,6}(?:' + ID + rb'){3,5}\x00?(' + INT + rb')'


def warp(t, swing):
    """Swing par croche : la 2e double croche est retardee. Loi calee sur un export MIDI de Maschine."""
    r = 1 + swing / 100 * 4 / 3
    h = 480 * r / (r + 1)
    c, x = divmod(t, 480)
    return int(c * 480 + (x * h / 240 if x < 240 else h + (x - 240) * (480 - h) / 240) + .5)


def rint(d, i):
    n = d[i]
    if n == 0:
        return 0, i + 1
    if n > 127:
        n = 256 - n
        return int.from_bytes(d[i + 1:i + 1 + n], 'little') - (1 << 8 * n) if d[i + 1] > 1 or n > 1 else -d[i + 1], i + 1 + n
    if n > 8:
        raise ValueError('entier invalide a %#x' % i)
    return int.from_bytes(d[i + 1:i + 1 + n], 'little'), i + 1 + n


def enc(v):
    n = (v.bit_length() + 7) // 8
    return bytes([n]) + v.to_bytes(n, 'little')


def ident(d, i):
    return rint(d, i + 3 if d[i:i + 3] == b'\1\1\0' else i + 4 if d[i:i + 3] == b'\1\1\1' and d[i + 4] <= 3 else i)


def pointer(d, i):
    c, i = rint(d, i)
    if c < 0:
        return c, None, i
    o, i = ident(d, i)
    return c, o, i


class Group:
    def __init__(self, path):
        d = self.data = open(path, 'rb').read()
        self.kinds = {}
        for m in re.finditer(rb'\x01(.)\x01.' + NI + rb'(\w+Event)', d, re.S):
            self.kinds[m[1][0]] = m[2].decode()
        self.swing, self.cycle = self._swing(os.path.basename(path)[:-6].strip())
        raw = self._headers()
        order = sorted({s[1] for p in raw for s in p[2]})
        cls = raw[0][2][0][0] if raw else 0
        self.sounds = self._sounds(cls, order)
        self.patterns = [Pattern(n, l, {order.index(s): self._sequence(c, q, l) for _, s, c, q in sl if q is not None})
                         for n, l, sl in raw]

    def _swing(self, name):
        n = name.encode()
        res = 0, 0
        for m in re.finditer(rb'\x01(.)' + re.escape(n) + rb'\s*' + SWING.replace(rb'\1', rb'\2'), self.data, re.S):
            v = struct.unpack('<f', m[2])[0]
            if 0 <= v <= 100:
                res = (v if v > .01 else 0), rint(m[3], 0)[0]
        return res

    def _headers(self):
        d, out, pos = self.data, [], 0
        def sure(m):            # deux longueurs egales, multiples d'une double croche, et nom coherent
            a = rint(m[2], 0)[0]
            return a >= 960 and a % 240 == 0 and a == rint(m[3], 0)[0] and (len(m[1]) == 1 or (len(m[1]) - 2 == m[1][1] and min(m[1][2:]) >= 32))
        heads = list(HEAD.finditer(d, max(0, d.find(NI))))
        safe = [m.start() for m in heads if sure(m)]
        near = {m.start() for m in NEAR.finditer(d, max(0, d.find(NI)))}
        for m in heads:
            strict = m.start() in near
            if not strict and not sure(m):
                continue
            name = m[1][2:]
            length = rint(m[2], 0)[0]
            if m.start() < pos or (name and len(name) != m[1][1]) or not 0 < length <= 3840 * 256:
                continue
            far = sure(m)
            end = next((a for a in safe if a >= m.end(3)), len(d)) if far else len(d)
            starts = [m.end(3) + x.end() for x in re.finditer(rb'\xff\x01(?=\xff\x01)', d[m.end(3):end])]
            starts = [x + 2 for x in starts] if far else [x + 2 for x in starts[:1]]
            if far:             # automation avant la liste des sons
                starts += [m.end(3) + x.end() for x in TAIL.finditer(d[m.end(3):end])]
            for x in starts:
                try:
                    slots, e = self._slots(x)
                    if not strict and any(m.start() < q < x for q in near):
                        break           # un vrai en-tete suit : parasite
                    pos = e
                    out.append((name.decode('utf-8', 'replace'), length, slots))
                    break
                except (ValueError, IndexError):
                    pass
        return out

    def _slots(self, i):
        d, slots = self.data, []
        while d[i] == 0:
            i += 1
        n, i = rint(d, i)
        if not 0 < n <= 64:
            raise ValueError
        for k in range(n):
            while d[i] == 0:
                i += 1
            c, s, i = pointer(d, i)
            while d[i] == 0:
                i += 1
            if d[i:i + 3] == b'\1\1\1':
                i += 2
            _, _, i = pointer(d, i)
            qc, q, i = pointer(d, i)
            if s is None or s < 1 or c < 1 or (slots and c != slots[0][0]):
                raise ValueError
            slots.append((c, s, qc, q))
        return slots, i

    def _sounds(self, cls, order):
        d, at = self.data, []
        for k, s in enumerate(order):
            m = re.search(re.escape(enc(cls)) + b'(?:\1\1\0)?' + re.escape(enc(s)), d)
            at.append(m.start() if k else 0)
        at.append(len(d))
        out = []
        for k in range(len(order)):
            a, b = at[k], at[k + 1]
            n = next((m for m in NAME.finditer(d, a, b) if m[1][0] == len(m[2])), None)
            zones = []
            for w in WAV.finditer(d, a, b):
                if w[1][0] < len(w[2]):
                    continue
                p = PARAM.finditer(d, w.end(), min(b, w.end() + 1100))
                v = [rint(q[1], 0)[0] for q in p][8:11]
                if zones and v[:1] == [0] and v[2:] == [0]:
                    continue
                zones.append((re.split(rb'[/\\]', w[2])[-1].rsplit(b'.', 1)[0].decode('utf-8', 'replace'), *v))
            out.append(Sound(n[2].decode('utf-8', 'replace') if n else '', zones))
        return out

    def _sequence(self, cls, obj, plen):
        d = self.data
        i = re.search(re.escape(enc(cls)) + b'(?:\1\1\0)?' + re.escape(enc(obj)), d).end()
        if d[i:i + 3] == b'\0\1\2':
            i += 3
        count, i = rint(d, i)
        notes, last = [], obj
        for k in range(count):
            t = 0
            if k == 0 and d[i:i + 2] == b'\0\0':
                while d[i] == 0:
                    i += 1
                v, e = rint(d, i)
                if d[e] == 1 and d[e + 1] in self.kinds and d[e + 2] in (1, 2, 3):
                    t, i = v, e
            else:
                t, i = rint(d, i)
            c, i = rint(d, i)
            kind = self.kinds[c]
            back = None
            if d[i] in (1, 2, 3) and d[i + 1:i + 4] != b'\x1d' + NI[:2] and d[i + 1:i + 4] != b'\x1e' + NI[:2]:
                o, e = rint(d, i)
                if o <= last:                       # note deja definie, partagee avec un autre pattern
                    i = re.search(re.escape(enc(c)) + rb'(?:\x01.' + NI + rb'\w+Event\x01\x01(?:\x00|\x01\x01))?' + re.escape(enc(o)), d, re.S).start() + len(enc(c))
                    back = e
                last = max(last, o)
            if d[i + 2:i + 2 + len(NI)] == NI:
                i += 2 + d[i + 1]
            if kind.endswith('ModulationEvent'):
                _, i = ident(d, i)
                if d[i:i + 2] == b'\0\0':
                    i += 2
                _, i = ident(d, i)
                _, i = rint(d, i)
                _, _, i = pointer(d, i)
                i = i + 4 if kind.startswith('Float') else rint(d, i)[1]
                _, i = ident(d, back if back is not None else i)
                continue
            for _ in range(2 if kind == 'MidiEvent' else 3):
                _, i = ident(d, i)
            _, i = rint(d, i)
            v = []
            for _ in range(1 if kind == 'AudioEvent' else 3):
                x, i = rint(d, i)
                v.append(x)
            if kind == 'AudioEvent' and d[i] in (1, 255):
                _, _, i = pointer(d, i)
            if back is not None:
                i = back
            _, i = ident(d, i)
            if kind == 'NoteEvent':
                assert 0 <= v[1] < 128 and 0 <= v[2] < 128 and v[0] >= 0, (hex(i), v)
                notes.append(Note(t, v[0], v[1], v[2]))
            elif kind == 'AudioEvent':
                notes.append(Note(t, min(v[0], plen), -1, 127))
        return notes
