$ErrorActionPreference = 'Stop'
$root = 'C:\ChummerCoreTests'
$source = (Resolve-Path $env:GITHUB_WORKSPACE).Path
$handoff = Join-Path $env:RUNNER_TEMP 'core-windows-tests'
New-Item $root -ItemType Directory | Out-Null
Set-Location $root
git -c core.autocrlf=false -c core.longpaths=true clone --quiet --no-checkout --no-hardlinks $source core
if ($LASTEXITCODE -ne 0) { throw 'Core clone failed' }
git -C core config core.autocrlf false
# Canonical text fixtures are hashed byte-for-byte, including line endings.
git -C core config core.eol lf
git -C core config core.longpaths true
git -C core checkout --quiet --detach $env:GITHUB_SHA
if ($LASTEXITCODE -ne 0) { throw 'Core checkout failed' }
$graph = New-Item "$root\core\Chummer.Tests\bin\Release\net10.0" -ItemType Directory -Force
& tar.exe -xf "$handoff\graph.tar.gz" -C $graph.FullName
if ($LASTEXITCODE -ne 0) { throw 'Could not extract test binaries' }
Copy-Item "$handoff\windows-selection.json" $root
Copy-Item "$source\scripts\ai\run-ordinary-windows-tests.ps1" "$root\test.ps1"
$out = New-Item "$root\result" -ItemType Directory
$user = 'ChummerTestUser'
$account = "$env:COMPUTERNAME\$user"
$password = 'T9!' + [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
$standard = New-LocalUser -Name $user -Password (ConvertTo-SecureString $password -AsPlainText -Force) -AccountNeverExpires
if (-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object SID -eq $standard.SID)) { Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $standard }
if (Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object SID -eq $standard.SID) { throw 'Test user unexpectedly has administrator membership' }
# Enable the ordinary Windows developer-mode symlink API on this disposable VM for the existing reparse-point case.
$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock'
New-Item $key -Force | Out-Null
New-ItemProperty $key -Name AllowDevelopmentWithoutDevLicense -PropertyType DWord -Value 1 -Force | Out-Null
icacls $root /grant "${account}:(OI)(CI)RX" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Test input access failed' }
icacls $out.FullName /grant "${account}:(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Test output access failed' }
$secondaryLogon = Get-Service seclogon
if ($secondaryLogon.Status -ne 'Running') { Start-Service seclogon }
$cred = [pscredential]::new($account, (ConvertTo-SecureString $password -AsPlainText -Force))
$powerShell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$process = Start-Process -FilePath $powerShell -ArgumentList '-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','RemoteSigned','-File',"$root\test.ps1" -Credential $cred -LoadUserProfile -UseNewEnvironment -WorkingDirectory "$root\core" -PassThru
Write-Output 'Started the standard-user Windows test process.'
try {
    if (-not $process.WaitForExit(65 * 60 * 1000)) { throw 'Windows tests exceeded 65 minutes' }
    if ($process.ExitCode -ne 0 -or -not (Test-Path "$out\native-windows.trx")) {
        if (Test-Path "$out\error.txt") { Write-Output (Get-Content "$out\error.txt" -TotalCount 1) }
        throw "Windows test process failed (exit $($process.ExitCode))."
    }
} finally { $process.Dispose() }

Set-Location "$root\core"
python scripts/ai/verify-hosted-ntfs.py "$root\windows-selection.json" "$out\native-windows.trx" $graph.FullName --results "$env:RUNNER_TEMP\verified-windows-tests"
if ($LASTEXITCODE -ne 0) { throw 'Native result verification failed' }
