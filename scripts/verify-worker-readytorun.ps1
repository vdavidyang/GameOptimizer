<# .SYNOPSIS
  Verify the published Worker managed PE contains a ReadyToRun native header (REL-04).
#>
param([string]$Path = 'artifacts/publish/worker/GameOptimizer.Worker.dll')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Reflection.Metadata
$stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $Path))
$reader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
try {
    $native = $reader.PEHeaders.CorHeader.ManagedNativeHeaderDirectory
    if ($native.Size -lt 4 -or $native.RelativeVirtualAddress -eq 0) { throw 'Worker has no ReadyToRun native header' }
    $header = $reader.GetSectionData($native.RelativeVirtualAddress).GetReader()
    if ($header.ReadUInt32() -ne 0x00525452) { throw 'Worker native header is not ReadyToRun (RTR)' }
    Write-Host "ReadyToRun verified: $Path (native header $($native.Size) bytes)"
}
finally {
    $reader.Dispose()
    $stream.Dispose()
}
