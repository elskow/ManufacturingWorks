import re
import sys
from pathlib import Path

SRS = Path("SRS.md")
CONTRACT = Path("api/openapi.yaml")
KNOWN_TAGS = {
    "Platform", "MasterData", "Inventory", "Procurement",
    "Manufacturing", "Sales", "Quality", "Accounting", "Reporting",
}
CODE = re.compile(r"\b[A-Z][A-Z0-9]*_[A-Z0-9_]{2,}\b")
REQUIREMENT = re.compile(r"\b(?:REQ|NFR)-[A-Z]{2,4}-\d{3}\b")


def main():
    srs = SRS.read_text(encoding="utf-8")
    contract = CONTRACT.read_text(encoding="utf-8")
    findings = []

    for code in sorted(set(CODE.findall(contract)) - set(CODE.findall(srs))):
        findings.append(f"error code {code} is not defined in the SRS")
    for requirement in sorted(set(REQUIREMENT.findall(contract)) - set(REQUIREMENT.findall(srs))):
        findings.append(f"x-requirement {requirement} does not exist in the SRS")

    operations = len(re.findall(r"^      operationId: ", contract, re.M))
    summaries = len(re.findall(r"^      summary: ", contract, re.M))
    requirements = len(re.findall(r"^      x-requirement: ", contract, re.M))
    if not operations == summaries == requirements:
        findings.append(
            f"operation/summary/x-requirement counts differ: {operations}/{summaries}/{requirements}"
        )

    for tag in sorted(set(re.findall(r"^      tags: \[([A-Za-z]+)\]$", contract, re.M))):
        if tag not in KNOWN_TAGS:
            findings.append(f"unknown tag {tag}")

    for line in contract.splitlines():
        if re.search(r"\bnullable:", line):
            findings.append("OpenAPI 3.1 forbids nullable; use a type union")
            break

    for finding in findings:
        print(finding)
    print(f"{'PASS' if not findings else 'FAIL'} contract gates ({operations} operations)")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
