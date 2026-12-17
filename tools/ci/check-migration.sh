set -euo pipefail
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cp -R src "$tmp/"
cd "$tmp"
dotnet tool install --tool-path "$tmp/bin" dotnet-ef --version 10.0.0
dotnet new console -n Probe -f net10.0
dotnet add Probe reference src/VNM.TimeTracker.Infrastructure
dotnet add Probe package Microsoft.EntityFrameworkCore.Design --version 10.0.0
cat > Probe/Program.cs <<'CS'
using Microsoft.EntityFrameworkCore.Design;
using VNM.TimeTracker.Infrastructure;
public class Factory : IDesignTimeDbContextFactory<ProductionContext>
{
    public ProductionContext CreateDbContext(string[] args) => ProductionContext.FromEnvironment();
}
public class Program { public static void Main() {} }
CS
bin/dotnet-ef migrations add EmptyProbe --project src/VNM.TimeTracker.Infrastructure --startup-project Probe
python3 - <<'PY'
from pathlib import Path
import re
file, = Path("src").rglob("*_EmptyProbe.cs")
for method in ("Up", "Down"):
    if not re.search(r"void " + method + r"\([^)]*\)\s*\{\s*\}", file.read_text()):
        raise SystemExit("Non-empty migration: " + method)
print("OK: empty Up and Down")
PY
