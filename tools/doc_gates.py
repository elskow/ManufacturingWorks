import collections
import re
import sys
from pathlib import Path

SRS = Path("SRS.md")
MODULE_TARGETS = {
    "SYS": 14, "PLT": 16, "MDM": 14, "INV": 24, "PRC": 18,
    "MFD": 22, "SLS": 16, "QLT": 12, "ACC": 26, "RPT": 10,
}
TARGET_NFR = 24
BANNED = re.compile(r"should|\bmay\b|as appropriate|etc\.|TBD", re.IGNORECASE)
PART_TWO_START = "## 24. Requirement conventions"
REQUIREMENT_HEADING = re.compile(r"^#### ((?:REQ|NFR)-[A-Z]{2,4}-\d{3}) — ")
USE_CASE_HEADING = re.compile(r"^#### (UC-[A-Z]{3}-\d{2}) — ")


def unfenced(text):
    kept, inside = [], False
    for line in text.splitlines():
        if line.lstrip().startswith("```"):
            inside = not inside
            kept.append("")
            continue
        kept.append("" if inside else line)
    return "\n".join(kept)


def blocks(text):
    current, collected = None, []
    for line in text.splitlines():
        heading = REQUIREMENT_HEADING.match(line) or USE_CASE_HEADING.match(line)
        if heading:
            if current:
                collected.append(current)
            current = (heading.group(1), [])
            continue
        if line.startswith("#"):
            if current:
                collected.append(current)
                current = None
            continue
        if current:
            current[1].append(line)
    if current:
        collected.append(current)
    return collected


def field(lines, label):
    prefix = f"**{label}.**"
    for line in lines:
        if line.startswith(prefix):
            return line[len(prefix):].strip()
    return ""


def acceptance_count(lines):
    inside, count = False, 0
    for line in lines:
        if line.startswith("**Acceptance.**"):
            inside = True
            continue
        if line.startswith("**"):
            inside = False
            continue
        if inside and line.startswith("- "):
            count += 1
    return count


def main():
    raw = SRS.read_text(encoding="utf-8")
    text = unfenced(raw)
    findings = []

    definitions = collections.Counter(
        re.findall(r"^#### ((?:REQ|NFR)-[A-Z]{2,4}-\d{3}|UC-[A-Z]{3}-\d{2}) ", text, re.M)
    )
    definitions.update(re.findall(r"^- \*\*(IV-[A-Z]{2,3}-\d{2})\*\*", text, re.M))
    definitions.update(re.findall(r"^\| (OI-\d{3}) \|", text, re.M))
    definitions.update(re.findall(r"^\| (DEC-\d{2}) \|", text, re.M))
    for identifier, count in definitions.items():
        if count != 1:
            findings.append(f"duplicate definition {identifier} appears {count} times")

    parsed = blocks(text)
    requirements = {i: l for i, l in parsed if i.startswith(("REQ-", "NFR-"))}
    use_cases = {i: l for i, l in parsed if i.startswith("UC-")}
    for identifier, lines in requirements.items():
        requirement = field(lines, "Requirement")
        if len(re.findall(r"\bshall\b", requirement)) != 1:
            findings.append(f"{identifier} does not state exactly one shall")
        if field(lines, "Priority") not in ("MVP", "Later"):
            findings.append(f"{identifier} has no MVP or Later priority")
        if field(lines, "Verification") not in ("Test", "Demonstration", "Analysis", "Inspection"):
            findings.append(f"{identifier} has no valid verification method")
        if not field(lines, "Source"):
            findings.append(f"{identifier} has no source")
        if acceptance_count(lines) < 1:
            findings.append(f"{identifier} has no acceptance bullet")

    per_module = collections.Counter(
        identifier.split("-")[1] for identifier in requirements if identifier.startswith("REQ-")
    )
    for module, target in MODULE_TARGETS.items():
        if per_module[module] != target:
            findings.append(f"REQ-{module} has {per_module[module]} blocks, expected {target}")
    nfr = sum(1 for identifier in requirements if identifier.startswith("NFR-"))
    if nfr != TARGET_NFR:
        findings.append(f"found {nfr} NFR blocks, expected {TARGET_NFR}")

    part_two = text[text.index(PART_TWO_START):]
    for match in BANNED.finditer(part_two):
        line = part_two.count("\n", 0, match.start()) + 1
        findings.append(f"hedged wording '{match.group(0)}' in Part II near Part II line {line}")

    headings = set(re.findall(r"^#{2,3} (\d+)\.", text, re.M))
    for section in sorted(set(re.findall(r"§(\d+)", text)) - headings, key=int):
        findings.append(f"section citation §{section} has no heading")

    matrix = set(re.findall(r"^\| `((?:REQ|NFR)-[A-Z]{3,4}-\d{3})` \|", text, re.M))
    for identifier in requirements:
        if identifier not in matrix:
            findings.append(f"{identifier} has no matrix row")
    use_case_coverage = set(re.findall(r"^\| `(UC-[A-Z]{3}-\d{2})` \|", text, re.M))
    for identifier in use_cases:
        if identifier not in use_case_coverage:
            findings.append(f"{identifier} has no coverage row")
    cited_by_use_case = set()
    for lines in use_cases.values():
        cited_by_use_case.update(re.findall(r"REQ-[A-Z]{3}-\d{3}", field(lines, "Requirements")))
    for identifier in requirements:
        if identifier.startswith(("REQ-SYS-", "NFR-")):
            continue
        if identifier not in cited_by_use_case:
            findings.append(f"{identifier} is not listed by any use case")
    invariant_citations = set()
    for lines in requirements.values():
        invariant_citations.update(re.findall(r"IV-[A-Z]{2,3}-\d{2}", field(lines, "Source")))
    for identifier in sorted(set(re.findall(r"\*\*(IV-[A-Z]{2,3}-\d{2})\*\*", text))):
        if identifier not in invariant_citations:
            findings.append(f"{identifier} is not cited by any requirement")

    for finding in findings:
        print(finding)
    print("PASS document gates" if not findings else f"FAIL {len(findings)} findings")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
