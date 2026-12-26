"""Create the AutoClutch release feed without changing shipped Framework binaries."""

import argparse
import hashlib
import io
import shutil
import subprocess
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

from verify_packages import verify


ROOT = Path(__file__).resolve().parents[1]
# The most recent pre-unification packages. The digest covers the complete published archive.
LEGACY = {
    "AutoCore": ("5.0.0", "net45", "Auto.Core", "7b13949573c775fa3d1ed2704c108cad5f47da08e1feb489707a0bdb6d9f9a69"),
    "AutoRepo": ("5.0.1", "net45", "Auto.Repo", "ea9c02f817a776b4d120864218af38ad206ea7641226933eb04fc0ac96ae9207"),
    "AutoService": ("5.0.0", "net45", "Auto.Service", "03d479df3900ebafad10db0d6cb84bcfa0985db6d6546315f227ef695960286e"),
    "AutoLog": ("5.0.0", "net45", "Auto.Log", "6e34bec1713fbddf53080977459a3400fcf09b7e35e825fae9b0f44e2327f4c0"),
    "AutoController": ("4.5.0", "net452", "Auto.Controller", "31c6ba495d033f9aa56be056dde519b0ce80c24545130661aaeb7a7cd156d2c8"),
    "ODataApiController": ("5.0.0", "net45", "Auto.ODataBaseController", "61c154d6d46dfee531704ae606832662ce464869932d8d6f28449cff4f015e24"),
}


def dotnet(*args):
    subprocess.run(["dotnet", *map(str, args)], cwd=ROOT, check=True)


def read_spec(archive):
    package = ET.fromstring(archive.read(next(n for n in archive.namelist() if n.endswith(".nuspec"))))
    # Use one XML vocabulary when copying elements across NuGet schema versions.
    for element in package.iter():
        element.tag = element.tag.rsplit("}", 1)[-1]
    return package


def read_legacy(package_id, version, digest):
    name = package_id.lower()
    url = f"https://api.nuget.org/v3-flatcontainer/{name}/{version}/{name}.{version}.nupkg"
    with urllib.request.urlopen(url, timeout=30) as response:
        content = response.read()
    if hashlib.sha256(content).hexdigest() != digest:
        raise ValueError(f"Published archive digest mismatch: {package_id} {version}")
    return ZipFile(io.BytesIO(content))


def add_file(files, stage, name, content):
    path = stage / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content)
    ET.SubElement(files, "file", src=name, target=path.parent.relative_to(stage).as_posix())


def combine(modern, archive, package_id, version, stage, output, project):
    legacy_version, tfm, assembly, digest = LEGACY[package_id.removeprefix("AutoClutch.")]
    if modern.findtext("metadata/version") != version:
        raise ValueError(f"Unexpected staging version for {package_id}")
    metadata = modern.find("metadata")
    dependencies = metadata.find("dependencies")
    if dependencies is None:
        dependencies = ET.SubElement(metadata, "dependencies")
        ET.SubElement(dependencies, "group", targetFramework="net10.0")
    framework = ".NETFramework" + ".".join(tfm[3:])
    legacy_group = ET.SubElement(dependencies, "group", targetFramework=framework)
    files = ET.SubElement(modern, "files")
    legacy_files = {}
    with read_legacy(package_id, legacy_version, digest) as legacy:
        legacy_metadata = read_spec(legacy).find("metadata")
        for dependency in legacy_metadata.findall("dependencies/dependency"):
            legacy_group.append(dependency)
        for tag in ("authors", "owners", "title", "summary", "tags", "copyright", "description", "releaseNotes"):
            old = legacy_metadata.find(tag)
            current = metadata.find(tag)
            if old is not None:
                if current is not None:
                    if tag == "description":
                        current.text = f"{old.text}\n\n.NET 10: {current.text}"
                    else:
                        current.text = old.text
                else:
                    metadata.append(old)
        for suffix in ("dll", "pdb"):
            name = f"lib/{tfm}/{assembly}.{suffix}"
            legacy_files[name] = legacy.read(name)
            add_file(files, stage, name, legacy_files[name])
    for name in archive.namelist():
        if name == "README.md" or (name.startswith("lib/net10.0/") and not name.endswith("/")):
            add_file(files, stage, name, archive.read(name))
    spec = stage / f"{package_id}.nuspec"
    ET.ElementTree(modern).write(spec, encoding="utf-8", xml_declaration=True)
    dotnet("pack", project, "--no-build", "--no-restore", "-o", output,
           f"-p:NuspecFile={spec}", f"-p:NuspecBasePath={stage}", "-v", "quiet")
    with ZipFile(output / f"{package_id}.{version}.nupkg") as package:
        for name, content in legacy_files.items():
            if package.read(name) != content:
                raise ValueError(f"Published Framework asset changed: {package_id}/{name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new or empty local feed directory")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.exists() and any(output.iterdir()):
        parser.error("output must be empty to avoid mixing package builds")
    version = ET.parse(ROOT / "DotNetCore/Directory.Build.props").findtext("PropertyGroup/UnifiedPackageVersion")
    with tempfile.TemporaryDirectory(prefix="autoclutch-pack-", dir=output.parent if output.parent.is_dir() else None) as temp:
        work = Path(temp)
        staging = work / "modern"
        ready = work / "ready"
        ready.mkdir()
        dotnet("pack", ROOT / "DotNetCore/AutoClutch.Core.slnx", "-c", "Release", "-o", staging,
               "-p:PackUnifiedStaging=true", "-v", "quiet")
        project = work / "NuspecPack.csproj"
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                           '<EnableDefaultItems>false</EnableDefaultItems></PropertyGroup></Project>', encoding="utf-8")
        dotnet("restore", project, "-v", "quiet")
        for path in sorted(staging.glob("*.nupkg")):
            with ZipFile(path) as archive:
                modern = read_spec(archive)
                package_id = modern.findtext("metadata/id")
                if package_id.removeprefix("AutoClutch.") in LEGACY:
                    combine(modern, archive, package_id, version, work / package_id, ready, project)
                else:
                    shutil.copyfile(path, ready / path.name)
        verify(ready, version)
        output.mkdir(parents=True, exist_ok=True)
        for package in ready.glob("*.nupkg"):
            shutil.copyfile(package, output / package.name)
    print(f"Packages: {output}")


if __name__ == "__main__":
    main()
