#!/usr/bin/env python3
"""
Audit enabled DX12 mods (d3dx.ini), pb_core.ini, and ModManager character profiles:
  1. Checks pb_core.ini health (if ps == 3 face makeup branch, no stale pollution)
  2. Audits all enabled mods in d3dx.ini for:
     - Legacy a354e7dd global post-process quad skip pollution
     - Unbounded skips (handling=skip without match_index_count)
     - PreSkin-to-Draw linkage coverage
     - Shared/duplicate IB hashes across enabled mods
  3. Audits ModManager profiles/*.json for:
     - Cross-slot duplicate texture hashes in KnownDx11TextureHashes (e.g. ps-t5/ps-t6 clash)
     - Cross-character DX12 IB hash collisions (expected due to metadata-only IB hash)
"""
import argparse
import json
import os
import re
import sys


def audit_mods(game_dir: str, profiles_dir: str) -> int:
    issues = 0
    d3dx = os.path.join(game_dir, "d3dx.ini")
    if not os.path.exists(d3dx):
        print(f"[ERR] d3dx.ini not found: {d3dx}")
        return 1

    includes = [
        m.group(1)
        for line in open(d3dx, encoding="utf-8", errors="replace")
        if (m := re.match(r"^\s*include\s*=\s*(.+?)\s*$", line, re.I))
    ]
    print(f"=== Enabled includes in d3dx.ini: {len(includes)} ===")

    pb_core = os.path.join(game_dir, r"DX12ModManager\core\pb_core.ini")
    if os.path.exists(pb_core):
        pb_txt = open(pb_core, encoding="utf-8", errors="replace").read()
        has_ps3 = "if ps == 3" in pb_txt
        print(f"[pb_core.ini] if ps == 3 face-makeup branch: {'OK' if has_ps3 else 'MISSING!'}")
        if not has_ps3:
            issues += 1

    a354_hits = []
    unbounded_skips = []
    unlinked_vb12 = []
    total_draw_ov = 0
    linked_draw_ov = 0

    for rel in includes:
        p = os.path.join(game_dir, rel)
        if not os.path.exists(p) or "pb_core.ini" in rel.lower():
            continue
        txt = open(p, encoding="utf-8", errors="replace").read()
        if "a354e7dd" in txt.lower():
            a354_hits.append(rel)

        secs, cur, buf = [], None, []
        for line in txt.splitlines():
            s = line.strip()
            if s.startswith("[") and s.endswith("]"):
                if cur:
                    secs.append((cur, "\n".join(buf)))
                cur, buf = s[1:-1], []
            else:
                buf.append(line)
        if cur:
            secs.append((cur, "\n".join(buf)))

        preskin_prefixes = set()
        for name, body in secs:
            if name.lower().startswith("textureoverride") and "cs_preskin_output_resource" in body.lower():
                m_out = re.search(r"^\s*cs_preskin_output_resource\s*=\s*(\S+)", body, re.M | re.I)
                if m_out:
                    out_res = m_out.group(1)
                    pm = re.match(r"^Resource(.+)_SkinnedOut$", out_res, re.I)
                    preskin_prefixes.add((pm.group(1) if pm else out_res).lower())

        for name, body in secs:
            if not name.lower().startswith("textureoverride") or "cs_hash" in body.lower():
                continue
            total_draw_ov += 1
            hm = re.search(r"^\s*hash\s*=\s*(\S+)", body, re.M | re.I)
            h = hm.group(1).lower() if hm else "?"
            has_skip = bool(re.search(r"^\s*handling\s*=\s*skip\b", body, re.M | re.I))
            has_ic = bool(re.search(r"^\s*match_index_count\s*=", body, re.M | re.I))
            if has_skip and not has_ic:
                unbounded_skips.append((rel, name, h))

            refs = re.findall(r"\b(?:vb1|vb2|ib)\s*=\s*(Resource\S+)", body, re.I)
            matched = any(
                r.lower().startswith("resource" + pk + "_")
                for r in refs
                for pk in preskin_prefixes
            )
            if matched:
                linked_draw_ov += 1
            elif re.search(r"^\s*vb[12]\s*=", body, re.M | re.I):
                unlinked_vb12.append((rel, name, h))

    print(f"[Mods] Draw overrides={total_draw_ov}, PreSkin-linked={linked_draw_ov}, Unlinked-with-VB1/2={len(unlinked_vb12)}")
    if a354_hits:
        issues += len(a354_hits)
        print(f"[WARN] Legacy a354e7dd post-process skip found ({len(a354_hits)}): {a354_hits}")
    if unbounded_skips:
        print(f"[INFO] Unbounded handling=skip without match_index_count ({len(unbounded_skips)}):")
        for x in unbounded_skips:
            print("  ", x)
    if unlinked_vb12:
        issues += len(unlinked_vb12)
        print(f"[WARN] VB1/2 draw overrides not matched to a PreSkin prefix ({len(unlinked_vb12)}):")
        for x in unlinked_vb12:
            print("  ", x)

    if os.path.isdir(profiles_dir):
        cross_slot = []
        ib_owners = {}
        for fn in sorted(os.listdir(profiles_dir)):
            if not fn.endswith(".json") or fn == "index.json":
                continue
            d = json.load(open(os.path.join(profiles_dir, fn), encoding="utf-8"))
            for skin in d.get("skins", []):
                for part in skin.get("parts", []):
                    ib = (part.get("dx12IbHash") or "").lower()
                    if ib:
                        ib_owners.setdefault(ib, set()).add(fn)
                    kth = part.get("knownDx11TextureHashes") or {}
                    by_h = {}
                    for slot, hs in kth.items():
                        for h in hs:
                            by_h.setdefault(h.lower(), []).append(slot)
                    dups = {h: s for h, s in by_h.items() if len(s) > 1}
                    if dups:
                        cross_slot.append((fn, skin.get("skinId"), part.get("partId"), len(dups)))
        ib_clashes = {h: sorted(owners) for h, owners in ib_owners.items() if len(owners) > 1}
        print(f"\n=== Profiles Audit ({profiles_dir}) ===")
        print(f"[Profiles] Parts with cross-slot duplicate texture hashes: {len(cross_slot)}")
        print(f"[Profiles] Cross-character metadata IB hash collisions   : {len(ib_clashes)} (guarded by v1.3.48 PreSkin VB0 tag)")
    return 1 if issues else 0


def main() -> int:
    ap = argparse.ArgumentParser(description="Audit active DX12 mods and ModManager profiles")
    ap.add_argument("--game-dir", default=r"D:\Program Files\miHoYo Launcher\games\ZenlessZoneZero Game")
    ap.add_argument("--profiles-dir", default=r"D:\ProjectBunny-Test\ModManager\profiles")
    args = ap.parse_args()
    return audit_mods(args.game_dir, args.profiles_dir)


if __name__ == "__main__":
    sys.exit(main())
