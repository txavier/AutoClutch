"""Check the assembled local feed, not the project outputs."""

import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile


UNIFIED = {
    "AutoCore": ("net45", "Auto.Core", "Auto.Core.Core"),
    "AutoRepo": ("net45", "Auto.Repo", "Auto.Repo.Core"),
    "AutoService": ("net45", "Auto.Service", "Auto.Service.Core"),
    "AutoLog": ("net45", "Auto.Log", "Auto.Log.Core"),
    "AutoController": ("net452", "Auto.Controller", "Auto.Controller.Core"),
    "ODataApiController": ("net45", "Auto.ODataBaseController", "Auto.ODataApiController.Core"),
}
MODERN_ONLY = {
    "AutoClutch.AutoRepo.Core.EntityFrameworkCore",
    "AutoClutch.AutoRepo.Core.PostgreSql",
    "AutoClutch.AutoRepo.Core.MongoDB",
    "AutoClutch.AutoRepo.Core.CosmosDb",
    "AutoClutch.AutoRepo.Core.OData",
    "AutoClutch.AutoCQRS",
    "AutoClutch.AutoRule",
    "AutoClutch.AutoError",
}


def check(condition, error):
    if not condition:
        raise ValueError(error)


def verify(feed, unified_version):
    seen = set()
    for path in feed.glob("*.nupkg"):
        with ZipFile(path) as package:
            spec = package.read(next(name for name in package.namelist() if name.endswith(".nuspec")))
            metadata = ET.fromstring(spec).find("{*}metadata")
            package_id = metadata.findtext("{*}id")
            check(package_id not in seen, f"Duplicate package ID: {package_id}")
            seen.add(package_id)
            assemblies = {name for name in package.namelist() if name.startswith("lib/") and name.endswith(".dll")}
            name = package_id.removeprefix("AutoClutch.")
            groups = metadata.findall("{*}dependencies/{*}group")
            modern = next((group for group in groups if group.get("targetFramework") == "net10.0"), None)
            for dependency in list(modern) if modern is not None else []:
                dep_id = dependency.get("id")
                check(not dep_id.endswith(".Core") or not dep_id.startswith("AutoClutch."),
                      f"{package_id} still depends on a replaced ID: {dep_id}")
                if dep_id.removeprefix("AutoClutch.") in UNIFIED:
                    check(dependency.get("version") == unified_version, f"{package_id} has a stale {dep_id} pin")
            if name in UNIFIED:
                tfm, legacy, current = UNIFIED[name]
                check(metadata.findtext("{*}version") == unified_version, f"Wrong version for {package_id}")
                check(assemblies == {f"lib/{tfm}/{legacy}.dll", f"lib/net10.0/{current}.dll"},
                      f"Wrong assets for {package_id}: {assemblies}")
                framework = ".NETFramework" + ".".join(tfm[3:])
                check({group.get("targetFramework") for group in groups} == {framework, "net10.0"},
                      f"Missing or unexpected dependency group for {package_id}")
                check(all(dep.get("id") not in {"EntityFramework", "TrackerEnabledDbContext", "elmah.corelibrary"}
                          for dep in modern), f"Legacy dependency leaked into {package_id} on .NET 10")
                if name in {"AutoController", "ODataApiController"}:
                    references = metadata.findall("{*}frameworkReferences/{*}group/{*}frameworkReference")
                    check(any(ref.get("name") == "Microsoft.AspNetCore.App" for ref in references),
                          f"{package_id} lost its ASP.NET Core framework reference")
            else:
                check(package_id in MODERN_ONLY and assemblies and
                      all(asset.startswith("lib/net10.0/") for asset in assemblies),
                      f"Unexpected package or assets for {package_id}: {assemblies}")
    expected = {f"AutoClutch.{name}" for name in UNIFIED} | MODERN_ONLY
    check(seen == expected, f"Missing packages: {sorted(expected - seen)}")
    print(f"Verified {len(seen)} package manifests and asset sets.")


if __name__ == "__main__":
    verify(Path(sys.argv[1]), sys.argv[2])
