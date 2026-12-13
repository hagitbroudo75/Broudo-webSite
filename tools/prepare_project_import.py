"""Prepares the projects from the shared Excel + Media folder for the site's project importer.

Usage: python3 -I tools/prepare_project_import.py "<folder with Broudo Projects.xlsx and Media/>"

Writes Seeding/Projects/projects.json and Seeding/Projects/Media/<slug>/ (images resized to at most 2400 px with
macOS sips). The site loads them at startup (Seeding/ProjectImporter.cs). Rows without the required columns are
skipped and listed; problems in a row are printed as warnings. Standard library only.
"""
import hashlib
import html
import json
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "Seeding" / "Projects"
NS = {"m": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
REL = "{http://schemas.openxmlformats.org/officeDocument/2006/relationships}id"
IMAGE_TYPES = {".jpg", ".jpeg", ".png", ".webp"}
MAX_SIZE = 2400

TYPES = {"new construction": "newConstruction", "renovation": "renovation"}
STATUSES = {"planning": "planning", "in progress": "inProgress", "completed": "completed", "sold": "sold", "for sale": "forSale"}
COLUMNS = {
    "Project name *": "name", "Project type *": "type", "Status *": "status", "Market *": "market",
    "Neighborhood": "neighborhood", "Location on card": "locationLabel", "Summary": "summary",
    "About the project": "body", "Main image alt text": "heroImageAltText", "Living area (sq ft)": "livingArea",
    "Bedrooms": "bedrooms", "Bathrooms": "bathrooms", "Lot size (acres)": "lotSize", "Style": "style", "Year": "year",
    "Show results": "showResults", "Result": "resultValue", "Result note": "resultNote",
}

warnings = []


def read_sheet(path, sheet_name):
    with zipfile.ZipFile(path) as book:
        strings = []
        if "xl/sharedStrings.xml" in book.namelist():
            for item in ET.fromstring(book.read("xl/sharedStrings.xml")).findall("m:si", NS):
                strings.append("".join(t.text or "" for t in item.iter("{%s}t" % NS["m"])))
        targets = {r.get("Id"): r.get("Target") for r in ET.fromstring(book.read("xl/_rels/workbook.xml.rels"))}
        sheet = next(s for s in ET.fromstring(book.read("xl/workbook.xml")).find("m:sheets", NS) if s.get("name") == sheet_name)
        target = targets[sheet.get(REL)].lstrip("/")
        target = target if target.startswith("xl/") else "xl/" + target
        rows = []
        for row in ET.fromstring(book.read(target)).iter("{%s}row" % NS["m"]):
            cells = {}
            for cell in row.findall("m:c", NS):
                column = re.match(r"[A-Z]+", cell.get("r")).group()
                value = cell.find("m:v", NS)
                inline = cell.find("m:is", NS)
                if cell.get("t") == "s" and value is not None:
                    cells[column] = strings[int(value.text)]
                elif inline is not None:
                    cells[column] = "".join(t.text or "" for t in inline.iter("{%s}t" % NS["m"]))
                elif value is not None:
                    cells[column] = value.text or ""
            rows.append(cells)
        return rows


def slugify(name):
    return re.sub(r"[^a-z0-9]+", "-", name.lower()).strip("-")


def display_name(name):
    """'1068 moores mill' -> '1068 Moores Mill'; words that already have capitals stay as written."""
    return " ".join(word if word != word.lower() else word[:1].upper() + word[1:] for word in name.split())


def number(value, project, label, decimals):
    if not value:
        return None
    try:
        parsed = round(float(value.replace(",", "")), decimals)
    except ValueError:
        warnings.append(f"{project}: {label} '{value}' is not a number, left empty.")
        return None
    return int(parsed) if decimals == 0 else parsed


def body_html(text):
    paragraphs = [p.strip() for p in re.split(r"\n\s*\n", text.replace("\r", "")) if p.strip()]
    return "".join("<p>" + "<br>".join(html.escape(line.strip()) for line in p.split("\n")) + "</p>" for p in paragraphs)


def natural_key(path):
    return [int(part) if part.isdigit() else part.lower() for part in re.split(r"(\d+)", path.name)]


def images(folder):
    if not folder.is_dir():
        return []
    return sorted((f for f in folder.iterdir() if f.suffix.lower() in IMAGE_TYPES and not f.name.startswith(".")), key=natural_key)


def prepare_image(source, target):
    """Copies an image as a JPEG of at most MAX_SIZE px; reading the file also downloads it from iCloud."""
    target.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(["sips", "-s", "format", "jpeg", "-s", "formatOptions", "82", "-Z", str(MAX_SIZE),
                    str(source), "--out", str(target)], check=True, capture_output=True)
    return target


def main(folder):
    folder = Path(folder)
    rows = read_sheet(folder / "Broudo Projects.xlsx", "Projects")
    header = {column: COLUMNS[title.strip()] for column, title in rows[0].items() if title.strip() in COLUMNS}
    media_folders = {p.name.lower(): p for p in (folder / "Media").iterdir() if p.is_dir() and not p.name.startswith("_")}

    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)
    projects, skipped = [], []
    for row in rows[2:]:  # row 2 explains the columns
        values = {field: row.get(column, "").strip() for column, field in header.items()}
        raw_name = values["name"]
        if not raw_name:
            continue
        missing = [label for label, field in [("type", "type"), ("status", "status"), ("market", "market")] if not values[field]]
        if missing:
            skipped.append(f"{raw_name} (missing: {', '.join(missing)})")
            continue

        name = display_name(raw_name)
        slug = slugify(name)
        project = {"name": name, "slug": slug, "market": values["market"]}
        project_type = TYPES.get(values["type"].lower())
        status = STATUSES.get(values["status"].lower())
        if not project_type or not status:
            skipped.append(f"{raw_name} (unknown type or status)")
            continue
        project["projectType"], project["projectStatus"] = project_type, status
        for field in ["neighborhood", "locationLabel", "summary", "heroImageAltText", "style", "resultValue", "resultNote"]:
            if values[field]:
                project[field] = values[field]
        if values["body"]:
            project["body"] = body_html(values["body"])
        for field, decimals in [("livingArea", 0), ("bedrooms", 0), ("bathrooms", 1), ("lotSize", 2), ("year", 0)]:
            parsed = number(values[field], name, field, decimals)
            if parsed is not None:
                project[field] = parsed
        if project.get("lotSize", 0) > 50:
            warnings.append(f"{name}: lot size {project['lotSize']} is not in acres (sq ft?), left empty.")
            del project["lotSize"]
        project["showResults"] = values["showResults"].lower() == "yes"

        media = media_folders.get(raw_name.lower())
        if media is None:
            warnings.append(f"{name}: no folder in Media, the project has no images.")
        else:
            target = OUT / "Media" / slug
            main_images = images(media / "Main")
            if len(main_images) > 1:
                warnings.append(f"{name}: {len(main_images)} images in Main, the first one is used.")
            if main_images:
                project["heroImage"] = prepare_image(main_images[0], target / "main.jpg").relative_to(OUT).as_posix()
            for field, sub in [("beforeImage", "Before"), ("afterImage", "After")]:
                found = images(media / sub)
                if found:
                    project[field] = prepare_image(found[0], target / f"{sub.lower()}.jpg").relative_to(OUT).as_posix()
            project["gallery"] = [prepare_image(image, target / f"gallery-{i:02d}.jpg").relative_to(OUT).as_posix()
                                  for i, image in enumerate(images(media / "Gallery"), 1)]

        # The importer updates a project only when its row or images changed
        digest = hashlib.sha256(json.dumps(project, sort_keys=True).encode())
        for image in sorted((OUT / "Media" / slug).glob("*.jpg")):
            digest.update(image.read_bytes())
        project["hash"] = digest.hexdigest()[:16]
        projects.append(project)
        print(f"  {name}: {len(project.get('gallery', []))} gallery images" + (", main image" if "heroImage" in project else ", NO main image"))

    (OUT / "projects.json").write_text(json.dumps({"projects": projects}, indent=1, ensure_ascii=False), encoding="utf-8")
    print(f"\n{len(projects)} projects ready in {OUT}")
    if skipped:
        print(f"\nSkipped ({len(skipped)}):\n  " + "\n  ".join(skipped))
    if warnings:
        print("\nWarnings:\n  " + "\n  ".join(warnings))


if __name__ == "__main__":
    main(sys.argv[1])
