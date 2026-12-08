<#
.SYNOPSIS
  Verify the published Worker managed PE contains a ReadyToRun native header (REL-04).
#>
param([string]$Path = 'artifacts/publish/worker/GameOptimizer.Worker.dll')
$ErrorActionPreference = 'Stop'

# The release script runs under both Windows PowerShell 5.1 and pwsh.  Do not
# load System.Reflection.Metadata here: Windows PowerShell cannot resolve that
# .NET 10 shared-framework assembly and its transitive dependencies.  These
# helpers read only the fixed PE/CLI structures needed for the same check.
function Read-UInt16([byte[]]$Bytes, [int]$Offset, [string]$Field) {
    if ($Offset -lt 0 -or $Offset -gt ($Bytes.Length - 2)) {
        throw "PE is truncated while reading $Field"
    }
    return [BitConverter]::ToUInt16($Bytes, $Offset)
}

function Read-UInt32([byte[]]$Bytes, [int]$Offset, [string]$Field) {
    if ($Offset -lt 0 -or $Offset -gt ($Bytes.Length - 4)) {
        throw "PE is truncated while reading $Field"
    }
    return [BitConverter]::ToUInt32($Bytes, $Offset)
}

function Get-RawOffsetFromRva(
    [byte[]]$Bytes,
    [uint32]$Rva,
    [int]$SectionTableOffset,
    [uint16]$SectionCount,
    [uint32]$SizeOfHeaders) {
    $rvaValue = [uint64]$Rva
    if ($rvaValue -lt [uint64]$SizeOfHeaders) {
        if ($rvaValue -ge [uint64]$Bytes.Length) {
            throw ('RVA 0x{0:X8} points beyond the file headers' -f $Rva)
        }
        return [int]$rvaValue
    }

    for ($index = 0; $index -lt $SectionCount; $index++) {
        $sectionOffset = $SectionTableOffset + ($index * 40)
        if ($sectionOffset -lt 0 -or $sectionOffset -gt ($Bytes.Length - 40)) {
            throw 'PE is truncated while reading a section header'
        }

        # IMAGE_SECTION_HEADER: VirtualSize (+8), VirtualAddress (+12),
        # SizeOfRawData (+16), PointerToRawData (+20).
        $virtualSize = [uint64](Read-UInt32 $Bytes ($sectionOffset + 8) 'section VirtualSize')
        $virtualAddress = [uint64](Read-UInt32 $Bytes ($sectionOffset + 12) 'section VirtualAddress')
        $rawSize = [uint64](Read-UInt32 $Bytes ($sectionOffset + 16) 'section SizeOfRawData')
        $rawPointer = [uint64](Read-UInt32 $Bytes ($sectionOffset + 20) 'section PointerToRawData')
        $span = [Math]::Max($virtualSize, $rawSize)
        if ($rvaValue -lt $virtualAddress -or $rvaValue -ge ($virtualAddress + $span)) {
            continue
        }

        # A zero-filled tail (VirtualSize > SizeOfRawData) has no bytes on disk.
        $delta = $rvaValue - $virtualAddress
        if ($delta -ge $rawSize) {
            throw ('RVA 0x{0:X8} points into a section tail with no file data' -f $Rva)
        }
        $rawOffset = $rawPointer + $delta
        if ($rawOffset -gt [uint64]($Bytes.Length - 1)) {
            throw ('RVA 0x{0:X8} maps beyond the file' -f $Rva)
        }
        return [int]$rawOffset
    }

    throw ('RVA 0x{0:X8} does not map to a PE section' -f $Rva)
}

$resolvedPath = (Resolve-Path -LiteralPath $Path).Path
$bytes = [IO.File]::ReadAllBytes($resolvedPath)
if ($bytes.Length -lt 0x40) { throw 'Worker PE is truncated before the DOS header' }
if ((Read-UInt16 $bytes 0 'DOS signature') -ne 0x5A4D) { throw 'Worker is not a DOS/PE image (missing MZ)' }

$peOffset = [int](Read-UInt32 $bytes 0x3C 'PE header offset')
if ($peOffset -lt 0 -or $peOffset -gt ($bytes.Length - 4)) { throw 'Worker PE header offset is outside the file' }
if ((Read-UInt32 $bytes $peOffset 'PE signature') -ne 0x00004550) { throw 'Worker is not a PE image (missing PE signature)' }

$coffOffset = $peOffset + 4
$sectionCount = Read-UInt16 $bytes ($coffOffset + 2) 'section count'
$optionalSize = Read-UInt16 $bytes ($coffOffset + 16) 'optional header size'
$optionalOffset = $coffOffset + 20
if ($optionalSize -lt 2 -or $optionalOffset -gt ($bytes.Length - $optionalSize)) {
    throw 'Worker PE optional header is truncated'
}

$optionalMagic = Read-UInt16 $bytes $optionalOffset 'optional header magic'
if ($optionalMagic -eq 0x10B) {
    $numberOfDirectoriesOffset = $optionalOffset + 92
    $directoryOffset = $optionalOffset + 96
}
elseif ($optionalMagic -eq 0x20B) {
    $numberOfDirectoriesOffset = $optionalOffset + 108
    $directoryOffset = $optionalOffset + 112
}
else {
    throw ('Worker PE has unsupported optional header magic 0x{0:X4}' -f $optionalMagic)
}

$sizeOfHeaders = Read-UInt32 $bytes ($optionalOffset + 60) 'SizeOfHeaders'
$directoryCount = Read-UInt32 $bytes $numberOfDirectoriesOffset 'data-directory count'
if ($directoryCount -le 14 -or $directoryOffset -gt ($bytes.Length - 8) -or
    [uint64]$directoryOffset + ([uint64]$directoryCount * 8) -gt [uint64]$bytes.Length) {
    throw 'Worker PE has no complete CLI data directory'
}

# IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR (14) points to IMAGE_COR20_HEADER.
$cliDirectoryOffset = $directoryOffset + (14 * 8)
$cliRva = Read-UInt32 $bytes $cliDirectoryOffset 'CLI header RVA'
$cliSize = Read-UInt32 $bytes ($cliDirectoryOffset + 4) 'CLI header size'
if ($cliRva -eq 0 -or $cliSize -lt 72) { throw 'Worker has no complete CLR header' }

$sectionTableOffset = $optionalOffset + $optionalSize
$cliOffset = Get-RawOffsetFromRva $bytes $cliRva $sectionTableOffset $sectionCount $sizeOfHeaders
if ([uint64]$cliOffset + 72 -gt [uint64]$bytes.Length) { throw 'Worker CLR header extends beyond the file' }

# IMAGE_COR20_HEADER.ManagedNativeHeaderDirectory is the final RVA/size pair,
# at byte offset 64 in the 72-byte header.
$nativeRva = Read-UInt32 $bytes ($cliOffset + 64) 'ManagedNativeHeader RVA'
$nativeSize = Read-UInt32 $bytes ($cliOffset + 68) 'ManagedNativeHeader size'
if ($nativeRva -eq 0 -or $nativeSize -lt 4) { throw 'Worker has no ReadyToRun native header' }

$nativeOffset = Get-RawOffsetFromRva $bytes $nativeRva $sectionTableOffset $sectionCount $sizeOfHeaders
if ([uint64]$nativeOffset + 4 -gt [uint64]$bytes.Length) { throw 'Worker ReadyToRun header extends beyond the file' }
if ((Read-UInt32 $bytes $nativeOffset 'ReadyToRun signature') -ne 0x00525452) {
    throw 'Worker native header is not ReadyToRun (RTR)'
}

Write-Host "ReadyToRun verified: $Path (native header $nativeSize bytes)"
