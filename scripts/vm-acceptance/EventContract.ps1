function Test-OptimizationEventContract {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [object[]]$Rows
    )

    $baseFields = @('timestamp', 'operation', 'target', 'processId', 'status')
    $extensionFields = @('version', 'source', 'correlationId', 'explanation')
    $allowedFields = @($baseFields + $extensionFields)
    $errors = [System.Collections.Generic.List[string]]::new()

    for ($i = 0; $i -lt $Rows.Count; $i++) {
        $row = $Rows[$i]
        if ($null -eq $row) {
            $errors.Add("row[$i]: null event")
            continue
        }

        $names = @($row.PSObject.Properties.Name)
        foreach ($field in $baseFields) {
            if ($field -notin $names) {
                $errors.Add("row[$i]: missing base field '$field'")
            }
        }
        foreach ($field in $names) {
            if ($field -notin $allowedFields) {
                $errors.Add("row[$i]: unexpected field '$field'")
            }
        }

        $version = $row.PSObject.Properties['version']
        $hasExtension = @($names | Where-Object { $_ -in $extensionFields }).Count -gt 0
        if ($null -ne $version) {
            if ($version.Value -ne 2) {
                $errors.Add("row[$i]: unsupported version '$($version.Value)'")
            }
        } elseif ($hasExtension) {
            $errors.Add("row[$i]: extension fields require version 2")
        }
    }

    return [pscustomobject]@{
        IsValid = $errors.Count -eq 0
        Errors = @($errors)
    }
}
