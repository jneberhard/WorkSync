#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
: "${WORKSYNC_QA_CONNECTION:?Set a disposable LOCAL PostgreSQL connection string (database name must start worksync_qa or worksync_foundation).}"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp "$repo/tests/tenant-isolation.cs.txt" "$work/Program.cs"
cat > "$work/Isolation.csproj" <<PROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><ProjectReference Include="$repo/WorkSync.csproj" /></ItemGroup>
</Project>
PROJ
"${DOTNET:-dotnet}" run --project "$work/Isolation.csproj"
