#!/usr/bin/env python3
import glob
import os
import re
import sys
import xml.etree.ElementTree as ET

REQUIRED_ASSEMBLIES = [
    "DurableApi.Domain",
    "DurableApi.Application",
    "DurableApi.Infrastructure",
    "DurableApi.Api",
    "DurableApi.Worker",
    "DurableApi.Migrator",
]


def parse_branch_counts(cond_cov: str | None) -> tuple[int, int]:
    if not cond_cov:
        return 0, 0
    m = re.search(r"\((\d+)/(\d+)\)", cond_cov)
    if not m:
        return 0, 0
    return int(m.group(1)), int(m.group(2))


def main() -> int:
    root_dir = sys.argv[1] if len(sys.argv) > 1 else "TestResults"
    reports = sorted(glob.glob(os.path.join(root_dir, "**", "coverage.cobertura.xml"), recursive=True))
    if not reports:
        print(f"ERROR: No coverage.cobertura.xml reports found under '{root_dir}'.", file=sys.stderr)
        return 1

    # (pkg, filename, line_num) -> [max_hits, max_covered_branches, total_branches]
    merged: dict[tuple[str, str, str], list[int]] = {}
    seen_packages: set[str] = set()

    for report in reports:
        if os.path.getsize(report) == 0:
            print(f"ERROR: Coverage report '{report}' is empty.", file=sys.stderr)
            return 1
        tree = ET.parse(report)
        root = tree.getroot()
        for pkg in root.findall("./packages/package"):
            pkg_name = pkg.attrib.get("name", "")
            if pkg_name not in REQUIRED_ASSEMBLIES:
                continue
            seen_packages.add(pkg_name)
            for cls in pkg.findall("./classes/class"):
                filename = cls.attrib.get("filename", "")
                for line in cls.findall("./lines/line"):
                    num = line.attrib.get("number", "")
                    hits = int(line.attrib.get("hits", "0"))
                    cov_br, tot_br = parse_branch_counts(line.attrib.get("condition-coverage"))
                    key = (pkg_name, filename, num)
                    if key not in merged:
                        merged[key] = [hits, cov_br, tot_br]
                    else:
                        merged[key][0] = max(merged[key][0], hits)
                        merged[key][1] = max(merged[key][1], cov_br)
                        merged[key][2] = max(merged[key][2], tot_br)

    missing = [asm for asm in REQUIRED_ASSEMBLIES if asm not in seen_packages]
    if missing:
        print(f"ERROR: Coverage report omitted required production assemblies: {missing}", file=sys.stderr)
        return 1

    if not merged:
        print("ERROR: Merged coverage report has zero lines.", file=sys.stderr)
        return 1

    per_pkg: dict[str, list[int]] = {asm: [0, 0, 0, 0] for asm in REQUIRED_ASSEMBLIES}
    for (pkg_name, _, _), (hits, cov_br, tot_br) in merged.items():
        stats = per_pkg[pkg_name]
        stats[0] += 1
        if hits > 0:
            stats[1] += 1
        stats[2] += tot_br
        stats[3] += cov_br

    total_lines = sum(v[0] for v in per_pkg.values())
    covered_lines = sum(v[1] for v in per_pkg.values())
    total_branches = sum(v[2] for v in per_pkg.values())
    covered_branches = sum(v[3] for v in per_pkg.values())

    for asm in REQUIRED_ASSEMBLIES:
        tl, cl, tb, cb = per_pkg[asm]
        lp = (cl / tl * 100.0) if tl else 0.0
        bp = (cb / tb * 100.0) if tb else 100.0
        print(f"  {asm}: line={lp:.2f}% ({cl}/{tl}), branch={bp:.2f}% ({cb}/{tb})")

    line_pct = (covered_lines / total_lines * 100.0) if total_lines else 0.0
    branch_pct = (covered_branches / total_branches * 100.0) if total_branches else 0.0
    print(f"TOTAL handwritten production coverage: line={line_pct:.2f}% ({covered_lines}/{total_lines}), branch={branch_pct:.2f}% ({covered_branches}/{total_branches})")

    failed = False
    if line_pct < 80.0:
        print(f"ERROR: Line coverage {line_pct:.2f}% is below required 80.00%.", file=sys.stderr)
        failed = True
    if branch_pct < 80.0:
        print(f"ERROR: Branch coverage {branch_pct:.2f}% is below required 80.00%.", file=sys.stderr)
        failed = True

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
