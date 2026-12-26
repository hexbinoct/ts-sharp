#!/usr/bin/env python3
"""When to collect: plays rules on the measured heaps of nine compilations (docs/GC.md, 4.3.2).

    python3 tools/gcmodel/rules.py

For each project the MB alive after so many MB were allocated, measured with a full collection every 24 MB (type-fest 256) in a parallel run.
Prints the peak in MB (with 35 MB for the process, 2.5 % for the tables, 11 % of the live heap lost in small gaps), the number of
collections, and the MB that are marked in all of them (at about 7 GB/s with 4 threads). For TypeScript 6 --noEmit it says 391 MB,
2 collections, 448 MB; measured were 390, 2, and 450. The collections at the end of projects are not in it.
"""
import math

CURVES = {
    "ky": """0:0 24:16 44:17""",
    "yjs": """0:0 24:21 48:36 72:52 96:66 120:74 144:85 168:97 192:109 194:111""",
    "react-hook-form": """0:0 25:17 49:38 73:53 97:69 121:82 145:92 169:97 193:104 217:109""",
    "react-hook-form with tests": """0:0 24:21 48:43 72:60 96:80 120:94 144:112 168:124 192:134 216:142 240:149 264:156 288:165 312:175 336:180 360:190
        384:200 408:210 432:220 456:230 480:239 504:248 528:256 552:262 576:271 600:282 626:294 650:303 674:313""",
    "vscode-languageserver -b": """0:0 24:13 48:20 72:21 96:27 120:32 144:46 168:59 192:64 216:36 240:34 264:54 288:71 312:85 336:100 360:113 384:122 408:86
        432:100 456:113 480:91 504:105 528:86 552:89 576:86 600:104 624:119 648:132 672:120 696:121 720:134 744:121 768:115
        792:129 816:141 840:121 864:120 888:133 912:117 936:120 960:133 984:114 1008:115 1032:129 1056:141 1080:126 1104:139""",
    "TypeScript 6 --noEmit": """0:0 24:20 48:42 72:65 96:88 120:108 144:125 168:142 192:155 216:167 240:179 264:187 288:198 312:208 336:217 360:227
        384:237 408:247 432:257 456:264 464:270""",
    "TypeScript 6 emit": """0:0 24:20 48:42 72:65 96:87 120:108 144:125 168:142 192:155 216:166 240:178 264:187 288:198 312:208 336:217 360:227
        384:237 408:247 432:257 456:265 480:269 504:275 528:284 552:289 577:277 601:282 626:288 650:284 674:290 698:296 724:298
        749:311 776:322""",
    "TypeScript 6 -b": """0:0 24:18 48:40 72:62 96:84 120:105 144:122 168:139 192:152 216:164 240:176 264:185 288:196 312:206 336:215 360:225
        384:235 408:245 432:255 456:264 480:276 505:276 529:276 553:60 577:58 601:77 625:89 649:99 673:109 697:121 721:133
        745:144 769:154 793:165 817:170 841:79 865:94 889:71 913:82 937:89 961:96 985:105 1009:112 1033:114 1057:92 1081:111
        1105:123 1129:132 1153:142 1177:154 1201:165 1225:176 1249:187""",
    "type-fest": """0:0 256:166 512:286 768:415 1024:540 1280:658 1536:780 1792:868 2048:975 2304:1077 2560:1192 2819:1295 3075:1402
        3331:1479 3587:1519 3843:1550 4099:1649 4355:1682 4611:1698 4867:1734 5125:1770 5381:1813 5637:1849 5893:1922 6149:2047
        6407:2161 6663:2273 6919:2371 7175:2436 7431:2532 7687:2620 7943:2710 8199:2774 8455:2830 8711:2914 8967:3015 9223:3094
        9479:3125 9735:3211 9991:3304 10247:3389 10503:3445 10759:3483 11015:3512 11271:3578 11527:3690 11783:3714 12039:3747
        12295:3770 12551:3859 12807:3918 13063:3952 13319:4047 13575:4168 13831:4267 14087:4337 14343:4418 14599:4477 14855:4527
        15111:4608 15367:4687 15623:4828 15879:4914 16135:4983 16391:5030 16647:5088 16903:5185 17159:5272""",
}

RULES = {  # MB before the first collection, then how many until the next one, with so many alive
    "never": (1e9, lambda live: 1e9),
    "96, 96, live / 4": (96, lambda live: max(96, live / 4)),
    "192, 96, live * 0.75": (192, lambda live: max(96, live * 0.75)),
    "256, 128, live / 2": (256, lambda live: max(128, live / 2)),
    "256, 64 + live / 2": (256, lambda live: 64 + live / 2),
    "288, 128, live / 4": (288, lambda live: max(128, live / 4)),
    "288, 192, live / 4": (288, lambda live: max(192, live / 4)),
    "384, 128, live / 4": (384, lambda live: max(128, live / 4)),
    "192, 8 sqrt(live)": (192, lambda live: 8 * math.sqrt(live)),
    "256, 8 sqrt(live)": (256, lambda live: 8 * math.sqrt(live)),
    "288, 10 sqrt(live)": (288, lambda live: 10 * math.sqrt(live)),
    "288, 12 sqrt(live)": (288, lambda live: 12 * math.sqrt(live)),
}


def alive(curve, at):
    for (a, b), (c, d) in zip(curve, curve[1:]):
        if at <= c:
            return b + (d - b) * (at - a) / (c - a) if c > a else d
    return curve[-1][1]


def play(curve, first, rule, step=2):
    """A collection comes when the budget is used and also the memory that the process has."""
    size = free = since = collections = marked = at = 0
    budget = first
    while at < curve[-1][0]:
        at += step
        since += step
        if free < step and since >= budget:
            live = alive(curve, at)
            collections, marked = collections + 1, marked + live
            since, free, budget = 0, max(0, size - live * 1.11), rule(live)
        if free >= step:
            free -= step
        else:
            size += step
    return f"{size * 1.025 + 35:.0f}/{collections}/{marked:.0f}"


def main():
    curves = {name: [tuple(map(int, p.split(":"))) for p in text.split()] for name, text in CURVES.items()}
    print(f"{'':22}" + "".join(f"{name[-16:]:>18}" for name in curves))
    for name, (first, rule) in RULES.items():
        print(f"{name:22}" + "".join(f"{play(curve, first, rule):>18}" for curve in curves.values()))


if __name__ == "__main__":
    main()
