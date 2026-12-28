#requires -Version 7
<#
.SYNOPSIS
  Builds conflictz for Windows. Needs nothing beyond PowerShell 7 and Windows itself.

.DESCRIPTION
  Compiles src/ with the C# compiler that ships inside PowerShell 7, against the
  .NET Framework 4.8 that ships inside Windows. No SDK, no NuGet, no Visual Studio.

.PARAMETER Test
  Also builds and runs the tests. Exit code 1 when any fails.

.PARAMETER Filter
  With -Test, runs only the tests whose name contains this text.

.PARAMETER Version
  Version to stamp. Defaults to the one in the repository's package.json.

.EXAMPLE
  pwsh apps/windows/build.ps1 -Test
#>
param([switch]$Test, [string]$Filter = '', [string]$Version, [string]$OutDir = "$PSScriptRoot/dist")

$ErrorActionPreference = 'Stop'
if (-not $Version) { $Version = (Get-Content "$PSScriptRoot/../../package.json" -Raw | ConvertFrom-Json).version }
$numeric = ($Version -replace '-.*$', '') + '.0'

Add-Type -Path "$PSHOME/Microsoft.CodeAnalysis.dll", "$PSHOME/Microsoft.CodeAnalysis.CSharp.dll" -ErrorAction SilentlyContinue
$framework = "$env:windir/Microsoft.NET/Framework64/v4.0.30319"
if (-not (Test-Path "$framework/WPF/PresentationFramework.dll")) { throw '.NET Framework 4.8 not found.' }
$references = 'mscorlib', 'System', 'System.Core', 'System.Xaml', 'System.Drawing', 'System.Windows.Forms',
    'WPF/WindowsBase', 'WPF/PresentationCore', 'WPF/PresentationFramework', 'WPF/UIAutomationTypes', 'WPF/UIAutomationProvider' |
    ForEach-Object { [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile("$framework/$_.dll") }

$info = @"
using System.Reflection;
[assembly: AssemblyTitle("conflictz")]
[assembly: AssemblyProduct("conflictz")]
[assembly: AssemblyDescription("Visual Git merge conflict resolution")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("$numeric")]
[assembly: AssemblyFileVersion("$numeric")]
[assembly: AssemblyInformationalVersion("$Version")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
"@

function Invoke-Compiler([string[]]$Folders, [string]$Output, [string]$Kind, [string]$Main) {
    $parse = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::Latest)
    $trees = @([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($info, $parse, 'AssemblyInfo.cs', [Text.Encoding]::UTF8))
    foreach ($file in Get-ChildItem $Folders -Recurse -Filter *.cs | Sort-Object FullName) {
        $trees += [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName), $parse, $file.FullName, [Text.Encoding]::UTF8)
    }
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::$Kind).
        WithOptimizationLevel('Release').WithPlatform('X64').WithMainTypeName($Main).WithDeterministic($true)
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create([IO.Path]::GetFileNameWithoutExtension($Output),
        [Microsoft.CodeAnalysis.SyntaxTree[]]$trees, [Microsoft.CodeAnalysis.MetadataReference[]]$references, $options)

    # Same container the WPF build tools produce, so the fonts are reachable by pack:// address.
    $fonts = [IO.MemoryStream]::new()
    $writer = [Resources.ResourceWriter]::new($fonts)
    foreach ($font in Get-ChildItem "$PSScriptRoot/assets/fonts" -Filter *.ttf | Sort-Object Name) {
        $writer.AddResource("fonts/$($font.Name.ToLowerInvariant())", [IO.Stream][IO.MemoryStream]::new([IO.File]::ReadAllBytes($font.FullName)))
    }
    $writer.Generate()
    $packed = $fonts.ToArray()
    $writer.Dispose()
    $open = [Func[IO.Stream]] { [IO.MemoryStream]::new($packed) }.GetNewClosure()
    $embedded = [Microsoft.CodeAnalysis.ResourceDescription[]]@([Microsoft.CodeAnalysis.ResourceDescription]::new([IO.Path]::GetFileNameWithoutExtension($Output) + '.g.resources', $open, $true))

    $icon = [IO.File]::OpenRead("$PSScriptRoot/assets/icon.ico")
    $manifest = [IO.File]::OpenRead("$PSScriptRoot/assets/app.manifest")
    $resources = $compilation.CreateDefaultWin32Resources($true, $false, $manifest, $icon)
    $assembly = [IO.MemoryStream]::new()
    $result = $compilation.Emit($assembly, $null, $null, $resources, $embedded)
    $icon.Dispose(); $manifest.Dispose()

    $shown = $result.Diagnostics | Where-Object { $_.Severity -ge [Microsoft.CodeAnalysis.DiagnosticSeverity]::Warning }
    $shown | Select-Object -First 40 | ForEach-Object { Write-Host $_ -ForegroundColor ($_.Severity -eq 'Error' ? 'Red' : 'Yellow') }
    if ($env:GITHUB_ACTIONS) { $shown | Select-Object -First 5 | ForEach-Object { Write-Host "::error::$_" } }
    if (-not $result.Success) { Write-Host "Build failed: $Output" -ForegroundColor Red; exit 1 }
    New-Item -ItemType Directory -Force (Split-Path $Output) | Out-Null
    [IO.File]::WriteAllBytes($Output, $assembly.ToArray())
    Write-Host ('{0}  {1:N0} KB' -f $Output, ($assembly.Length / 1KB))
}

$OutDir = [IO.Path]::GetFullPath($OutDir)
if ($Test) {
    Invoke-Compiler "$PSScriptRoot/src", "$PSScriptRoot/tests" "$OutDir/tests/conflictz-tests.exe" 'ConsoleApplication' 'Conflictz.Tests.Runner'
    & "$OutDir/tests/conflictz-tests.exe" ([IO.Path]::GetFullPath("$PSScriptRoot/../../fixtures")) $Filter
    if ($LASTEXITCODE) { exit 1 }
}
Invoke-Compiler "$PSScriptRoot/src" "$OutDir/conflictz.exe" 'WindowsApplication' 'Conflictz.Program'
