<#
.SYNOPSIS
    Launches a long-running command as a detached WMI process.

.DESCRIPTION
    Background shells in this environment are reaped after roughly an hour
    (and definitely do not survive a long idle gap): when the shell's job is
    closed, its whole process tree - including a training run started with
    `dotnet run ... | Tee-Object` - is terminated mid-flight with no crash
    event and no exit log. When that happens during the ~25 minute dataset
    preparation phase, all progress is lost silently.

    This script instead creates the process through Win32_Process.Create, so
    its parent is the WMI service (WmiPrvSE), not the calling shell. The
    process is outside the shell's job object and keeps running after the
    launching shell exits or is reaped. Standard output/error are redirected
    to -LogFile (default: %TEMP%\detached-<timestamp>.log).

    Use this for training/evaluation runs expected to take more than a few
    minutes, e.g.:

        .\scripts\Run-Detached.ps1 `
            -File "dotnet" `
            -ArgumentList "run --project HorseRacingML -c Release -- --train-ensemble --minimum-race-date 2017-01-01 --seed-count 3 --ensemble-size 3" `
            -WorkingDirectory $PWD `
            -LogFile "$env:TEMP\train-ensemble.log"

    Poll progress with:  Get-Content <log> -Tail 20
    Stop it with:        taskkill /PID <pid-from-wrapper> /T /F
                         (the wrapper cmd.exe PID is printed at launch; the
                         actual worker is its child - /T kills the tree)
#>
param(
    [Parameter(Mandatory = $true)][string]$File,
    [string]$ArgumentList = "",
    [string]$WorkingDirectory = (Get-Location).Path,
    [string]$LogFile = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($LogFile)) {
    $LogFile = Join-Path $env:TEMP ("detached-" + (Get-Date -Format "yyyyMMddHHmmss") + ".log")
}

# Wrapper .cmd keeps quoting simple and owns the redirection.
$wrapper = Join-Path $env:TEMP ("hrml-detached-" + [guid]::NewGuid().ToString("N") + ".cmd")
$escapedWd = $WorkingDirectory -replace '"', ''
$escapedFile = $File -replace '"', ''
$escapedLog = $LogFile -replace '"', ''
$lines = @(
    "@echo off",
    "cd /d `"$escapedWd`"",
    "`"$escapedFile`" $ArgumentList > `"$escapedLog`" 2>&1"
)
Set-Content -Path $wrapper -Value $lines -Encoding ASCII

$commandLine = 'cmd.exe /c "' + $wrapper + '"'
$result = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
    CommandLine      = $commandLine
    CurrentDirectory = $WorkingDirectory
}

if ($result.ReturnValue -ne 0) {
    throw "Win32_Process.Create failed with ReturnValue=$($result.ReturnValue) for: $commandLine"
}

Write-Output "Detached PID (wrapper cmd.exe): $($result.ProcessId)"
Write-Output "Wrapper: $wrapper"
Write-Output "Log:     $LogFile"
Write-Output "Stop with: taskkill /PID $($result.ProcessId) /T /F"
