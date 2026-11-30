#!/usr/bin/env python3
"""Validate per-target Cobertura reports and publish a reproducible summary."""
import argparse
import math
import os
from pathlib import Path
import xml.etree.ElementTree as ET


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--expected", type=int, default=4)
    parser.add_argument("--minimum", type=float, default=0)
    args = parser.parse_args()
    if not math.isfinite(args.minimum) or not 0 <= args.minimum <= 100:
        parser.error("--minimum must be between 0 and 100")
    files = sorted(args.root.rglob("coverage.cobertura.xml"))
    if len(files) != args.expected:
        raise SystemExit(f"Expected {args.expected} coverage reports; found {len(files)}")
    lines = [
        "## Lens coverage",
        "",
        "| Report | Lines covered | Line coverage | Branch coverage |",
        "| --- | ---: | ---: | ---: |",
    ]
    rates = []
    for index, path in enumerate(files, 1):
        root = ET.parse(path).getroot()
        packages = root.findall("./packages/package")
        if {p.get("name") for p in packages} != {"Sunmeat.Lens", "Sunmeat.Lens.Roslyn", "Sunmeat.Lens.Raster"}:
            raise SystemExit(f"Unexpected coverage assembly in {path}")
        valid = int(root.attrib["lines-valid"])
        covered = int(root.attrib["lines-covered"])
        branches = int(root.attrib["branches-valid"])
        hit = int(root.attrib["branches-covered"])
        if valid <= 0 or not 0 <= covered <= valid or not 0 <= hit <= branches:
            raise SystemExit(f"Invalid coverage counters in {path}")
        rate = 100 * covered / valid
        rates.append(rate)
        branch_rate = f"{100 * hit / branches:.2f}%" if branches else "N/A"
        lines.append(f"| {index} | {covered}/{valid} | {rate:.2f}% | {branch_rate} |")
    lowest = min(rates)
    lines.extend(["", f"Lowest line coverage: **{lowest:.2f}%**.",
                  f"Configured minimum: **{args.minimum:.2f}%**. Target: **90%**.",
                  "", "Reports are separate test runs; they are not merged or averaged."])
    if lowest < 90:
        lines.append("Coverage is below the 90% project target.")
    summary = "\n".join(lines) + "\n"
    print(summary)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as output:
            output.write(summary)
    if lowest < args.minimum:
        raise SystemExit("Coverage is below the configured minimum")


if __name__ == "__main__":
    main()
