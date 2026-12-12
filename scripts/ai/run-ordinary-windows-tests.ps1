$ErrorActionPreference = 'Stop'
$root = 'C:\ChummerCoreTests'
$out = "$root\result"
$env:TEMP = "$out\temp"
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = "$out\cli"
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ROOT = 'C:\ChummerTestTools\dotnet'
$dotnet = "$env:DOTNET_ROOT\dotnet.exe"
try {
    New-Item $env:TEMP,$env:DOTNET_CLI_HOME -ItemType Directory | Out-Null
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Native tests require a standard user' }
    if ($identity.Name.Split('\')[-1] -ne 'ChummerTestUser') { throw 'Unexpected test user' }
    if ([IO.DriveInfo]::new('C').DriveFormat -ne 'NTFS') { throw 'Native tests require NTFS' }
    Set-Location "$root\core"
    if ((& $dotnet --version) -ne '10.0.103') { throw 'Wrong SDK' }
    $assembly = "$root\core\Chummer.Tests\bin\Release\net10.0\Chummer.Tests.dll"
    $cases = @((Get-Content -Raw "$root\windows-selection.json" | ConvertFrom-Json).cases)
    $methods = $cases.fqn | Sort-Object -Unique
    if (-not $methods -or @($methods | Where-Object { $_ -notmatch '^[A-Za-z_][A-Za-z0-9_.]*$' }).Count) { throw 'Invalid native test selection' }
    $filter = ($methods | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
    & $dotnet vstest $assembly "--TestCaseFilter:$filter" "--ResultsDirectory:$out" '--logger:trx;LogFileName=native-windows.trx' *> "$out\vstest.log"
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) { throw "vstest exit $exitCode" }
    [xml] $trx = Get-Content -Raw "$out\native-windows.trx"
    $rows = @($trx.SelectNodes('//*[local-name()="UnitTestResult"]'))
    if ($rows.Count -ne $cases.Count -or @($rows | Where-Object { $_.outcome -ne 'Passed' }).Count -ne 0) { throw 'Expected a passing NTFS result for every selected row' }
    exit 0
} catch { $_.Exception.Message | Set-Content "$out\error.txt"; exit 1 }
