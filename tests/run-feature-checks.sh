#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
: "${WORKSYNC_QA_CONNECTION:?Set a fresh disposable LOCAL PostgreSQL database name starting worksync_qa.}"
case "${1:-}" in my-work|meeting) feature=$1 ;; *) echo 'Usage: run-feature-checks.sh my-work|meeting' >&2; exit 2 ;; esac
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp "$repo/tests/$feature.cs.txt" "$work/Program.cs"
cat > "$work/FeatureChecks.csproj" <<PROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><ProjectReference Include="$repo/WorkSync.csproj" /></ItemGroup>
</Project>
PROJ
"${DOTNET:-dotnet}" run --project "$work/FeatureChecks.csproj"
