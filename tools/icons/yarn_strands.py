"""Adds to every library picture the yarn itself: four strands that leave the four pads at an end of the circuit, come
together, and go on as one twisted yarn. Run again to replace what it added before.

    python tools/icons/yarn_strands.py src/RhinoPlugin/Icons

All in the one colour of the yarn type. The twist is only hinted at, by thin slanted marks on a plain yarn (Junke,
2026-11-10). A first version drew two waves round each other, one of them paler: it made too much of the twist, and
Rhino drew the paler one very faint."""
import io, re, sys, glob, os

icons = sys.argv[1]
LEFT, RIGHT, MID = -14.0, 110.0, 24.0          # the view box is -14 0 124 48
FAN, WIDTH, MARKS = 10.0, 2.4, 3.6             # how far the strands run before they meet; the yarn's width; a mark every so far
MARK = '<!-- The yarn:'


def f(v):
    return ('%.2f' % v).rstrip('0').rstrip('.')


def side(pads, edge, sign):
    """pads: (x of the pad's middle, y of its middle) for the four pads of one end; edge: x of the end of the board;
    sign: -1 for the left end, +1 for the right end. Gives the paths of the strands and the yarn, the marks of the
    twist, and the dots of solder."""
    out = edge + sign * 1.5
    meet = out + sign * FAN
    end = LEFT if sign < 0 else RIGHT
    strands = ''.join('M%s %sH%sC%s %s %s %s %s %s' % (f(x), f(y), f(out), f(out + sign * 4.5), f(y), f(meet - sign * 4.5), f(MID), f(meet), f(MID))
                      for x, y in pads)
    yarn = 'M%s %sH%s' % (f(meet - sign * 0.6), f(MID), f(end))
    # The marks of the twist: short lines across the yarn, all slanted the same way, as on a twisted cord.
    marks, x = '', meet + sign * MARKS
    while (x - end) * sign < -1:
        marks += 'M%s %sL%s %s' % (f(x - 0.9), f(MID + WIDTH / 2 - 0.2), f(x + 0.9), f(MID - WIDTH / 2 + 0.2))
        x += sign * MARKS
    dots = ''.join('<circle cx="%s" cy="%s" r="0.95"/>' % (f(x), f(y)) for x, y in pads)
    return '    <path d="%s" stroke-width="1.1"/>\n    <path d="%s" stroke-width="%s"/>\n' % (strands, yarn, f(WIDTH)), marks, dots


for path in sorted(glob.glob(os.path.join(icons, '*.svg'))):
    s = io.open(path, encoding='utf-8', newline='').read()
    crlf = '\r\n' in s
    s = s.replace('\r\n', '\n')
    # What an earlier run added: from the comment to the group of the dots of solder.
    s = re.sub(r'  ' + re.escape(MARK) + r'.*?</g>\n  <g fill="#D9DDE3">.*?</g>\n', '', s, flags=re.S)
    s = re.sub(r'viewBox="[^"]*"', 'viewBox="%s 0 %s 48"' % (f(LEFT), f(RIGHT - LEFT)), s, count=1)
    board = re.search(r'<rect x="([0-9.]+)" y="[0-9.]+" width="([0-9.]+)" height="[0-9.]+" rx="[0-9.]+" fill="#E0A340"', s)
    left_edge, right_edge = float(board.group(1)), float(board.group(1)) + float(board.group(2))
    pads_group = re.search(r'<g fill="#F3D58A">(.*?)</g>', s, flags=re.S).group(1)
    pads = [(float(x) + float(w) / 2, float(y) + float(h) / 2)
            for x, y, w, h in re.findall(r'<rect x="([0-9.]+)" y="([0-9.]+)" width="([0-9.]+)" height="([0-9.]+)"', pads_group)]
    # The pads of the bus are the ones at the ends of the board; other pads, such as a motor's, are left out.
    ends = [([p for p in pads if p[0] - left_edge < 6], left_edge, -1), ([p for p in pads if right_edge - p[0] < 6], right_edge, 1)]
    paths, marks, dots = '', '', ''
    for group, edge, sign in ends:
        if not group:
            continue
        assert len(group) == 4, (path, group)
        p, m, d = side(group, edge, sign)
        paths += p
        marks += m
        dots += d
    add = ('  ' + MARK + ' a strand from each pad of the bus, soldered on it, and the strands as one twisted yarn. {c} is the colour of the\n'
           '       yarn type. Made by tools/icons/yarn_strands.py from the places of the pads. -->\n'
           '  <g fill="none" stroke="{c}" stroke-linecap="round">\n' + paths + '  </g>\n'
           '  <g fill="none" stroke="#FFFFFF" stroke-width="0.26"><path d="' + marks + '"/></g>\n'
           '  <g fill="#D9DDE3">' + dots + '</g>\n')
    assert s.rstrip().endswith('</svg>')
    s = s.rstrip()[:-len('</svg>')] + add + '</svg>\n'
    io.open(path, 'w', encoding='utf-8', newline='').write(s.replace('\n', '\r\n') if crlf else s)
    print(os.path.basename(path), len(pads), 'pads')
