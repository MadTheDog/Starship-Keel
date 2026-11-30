<#
.SYNOPSIS
Traces the stock rotor pose, child body ownership, contacts, and save paths in a private game assembly.
.DESCRIPTION
Read-only inspection. A changed trace requires developer review. Matching these observations
does not admit a passive joint or install a runtime patch.
#>
param(
    [Parameter(Mandatory)][string] $GameAssembly,
    [string] $CecilAssembly = (Join-Path $PSScriptRoot '../.refs/bepinex/Mono.Cecil.dll')
)

$ErrorActionPreference = 'Stop'
Add-Type -Path (Resolve-Path -LiteralPath $CecilAssembly).Path
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $GameAssembly).Path)

function Get-NativeMethod([string] $Type, [string] $Method) {
    $definition = $module.GetType($Type.Replace('+', '/'))
    $matches = @($definition.Methods | Where-Object Name -eq $Method)
    if ($matches.Count -ne 1 -or !$matches[0].HasBody) {
        throw "Review required for $Type::$Method. Expected one managed body."
    }
    return $matches[0]
}

function Assert-Trace([string] $Type, [string] $Method, [string[]] $Members) {
    $body = (Get-NativeMethod $Type $Method).Body
    $names = @($body.Instructions | ForEach-Object {
        if ($_.Operand -is [Mono.Cecil.MemberReference]) {
            "$($_.Operand.DeclaringType.FullName)::$($_.Operand.Name)"
        }
    })
    foreach ($member in $Members) {
        if ($names -cnotcontains $member) { throw "Review required for $Type::$Method. Missing $member." }
    }
    Write-Output "$Type::$Method -> $($Members -join ', ')"
}

function Get-AllTypes($Types) {
    foreach ($definition in $Types) {
        $definition
        if ($definition.HasNestedTypes) { Get-AllTypes $definition.NestedTypes }
    }
}

try {
    Write-Output "Inspecting $($module.FileName) (MVID $($module.Mvid))"
    # The stock brick initializer constructs the command and then stores the resulting brick.
    $initializer = Get-NativeMethod 'VoxelEngine.TabMechanism' '.cctor'
    $constructor = $null
    $checked = @()
    foreach ($instruction in $initializer.Body.Instructions) {
        if ($instruction.OpCode.Code -eq 'Newobj' -and $instruction.Operand.DeclaringType.Name -ceq 'CommandBrick`1') {
            $constructor = $instruction.Operand.DeclaringType.FullName
        }
        if ($instruction.OpCode.Code -eq 'Stsfld' -and $instruction.Operand.DeclaringType.FullName -ceq 'VoxelEngine.TabMechanism') {
            if ($instruction.Operand.Name -cin @('ROTATOR', 'HINGE')) {
                if ($constructor -cne 'CommandBrick`1<VoxelEngine.RotatorSystem>') {
                    throw "Review required for the $($instruction.Operand.Name) command binding."
                }
                $checked += $instruction.Operand.Name
                Write-Output "$($instruction.Operand.Name) -> $constructor"
            }
            $constructor = $null
        }
    }
    if ('ROTATOR' -cnotin $checked -or 'HINGE' -cnotin $checked) { throw 'Review stock rotor and hinge definitions.' }
    Assert-Trace 'VoxelEngine.RotatorSystem' 'SetJobData' @('VoxelEngine.MechanismJobs/RotatorJobData::angleId', 'VoxelEngine.MechanismJobs/RotatorJobData::entityDataId')
    Assert-Trace 'VoxelEngine.MechanismJobs/MechanismJob' 'Execute' @('VoxelEngine.MechanismJobs/RotatorJobData::ApplyRotationLocal', 'VoxelEngine.MechanismJobs/MechanismJob::transformDatas')
    Assert-Trace 'VoxelEngine.MechanismJobs/RotatorJobData' 'ApplyRotationLocal' @('Manager.SkyTransformData::localRotation', 'Manager.SkyTransformData::localPosition')
    Assert-Trace 'VoxelEngine.ChildrenEntity' 'get_Parent' @('VoxelEngine.ChildrenEntity::parent')
    Assert-Trace 'VoxelEngine.VoxelEntity' 'get_SkyRigidbody' @('VoxelEngine.VoxelEntity::get_Parent', 'VoxelEngine.ParentEntity::get_Rigidbody', 'VoxelEngine.EntityRigidbody::get_SkyRigidbody')
    Assert-Trace 'VoxelEngine.ParentEntity' 'Initialize' @('VoxelEngine.EntityRigidbody::.ctor', 'VoxelEngine.ParentEntity::set_Rigidbody')
    Assert-Trace 'Manager.SkyRigidbody/Handle' 'Register' @('Manager.SkyRigidbody::Entities', 'VoxelEngine.ParentEntity::worldColliderId')
    Assert-Trace 'Manager.SkyRigidbody/Handle' 'AddForceAtSystemPosition' @('Manager.SkyRigidbody/Data::force', 'Manager.SkyRigidbody/Data::torque', 'Manager.SkyRigidbody/Handle::set_Data')
    Assert-Trace 'VoxelEngine.BrickEntityResources/SetEntityDataJob' 'Execute' @('VoxelEngine.BrickEntityResources/ParentData::ultimateMasterRigidbodyId', 'VoxelEngine.BrickEntityResources/Data::ultimateMasterRigidbodyId')
    Assert-Trace 'VoxelEngine.EntityCollisionPoints' 'CollideWith' @('VoxelEngine.VoxelEntity::get_SkyRigidbody', 'Manager.ContactData::rigidbodyIdA', 'Manager.ContactData::rigidbodyIdB')
    Assert-Trace 'Manager.ContactResolveResources/ResolveContactJob' 'Execute' @('Manager.ContactData::rigidbodyIdA', 'Manager.ContactData::rigidbodyIdB', 'Manager.ContactResolveResources/ResolveContactJob::ApplyImpulse')
    Assert-Trace 'Manager.ContactResolveResources/ResolveContactJob' 'ApplyImpulse' @('Manager.SkyRigidbody/Data::ApplyImpulse')
    Assert-Trace 'VoxelEngine.ChildrenEntitySystem' 'RestoreStateIfCollision' @('VoxelEngine.ChildrenEntitySystem::prevState', 'VoxelEngine.ChildrenEntitySystem::ApplyTransform', 'VoxelEngine.ChildrenEntitySystem::StopMovement')
    Assert-Trace 'VoxelEngine.RotatorSystem' 'GetCustomData' @('VoxelEngine.RotatorSystem::get_saveData', 'MessagePack.MessagePackSerializer::Serialize')
    Assert-Trace 'VoxelEngine.RotatorSystem' 'OnSaveLoaded' @('VoxelEngine.RotatorSystem::set_saveData', 'VoxelEngine.RotatorSystem::SetJobData')
    # This pair of IDs looks like a joint contract by name. Check actual use across the module.
    $linkType = 'Manager.SkyRigidbody/LinkConstrainData'
    if (!$module.GetType($linkType)) { throw "Review required for $linkType." }
    foreach ($type in (Get-AllTypes $module.Types)) {
        foreach ($method in $type.Methods) {
            if (!$method.HasBody) { continue }
            foreach ($instruction in $method.Body.Instructions) {
                $reference = $instruction.Operand
                if ($reference -isnot [Mono.Cecil.MemberReference]) { continue }
                if ($reference.FullName -ceq $linkType -or $reference.DeclaringType.FullName -ceq $linkType -or
                    ($reference.Name -ceq 'linkDatas' -and $reference.DeclaringType.FullName -ceq 'Manager.SkyRigidbody')) {
                    throw "Review potential constraint use in $($method.FullName)."
                }
            }
        }
    }
    Write-Output 'No direct IL use of SkyRigidbody.linkDatas or LinkConstrainData members in the game module.'
} finally {
    $module.Dispose()
}
