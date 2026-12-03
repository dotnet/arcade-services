param(
    [Parameter(Mandatory=$true)][string]$subscriptionName,
    [Parameter(Mandatory=$true)][string]$bicepparamFileName
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

az account set --subscription $subscriptionName

# creates a resource group `product-construction-service` in West US 2
az group create --name product-construction-service --location "West US 2"

$paramFile = Join-Path -Path $PSScriptRoot -ChildPath $bicepparamFileName
az deployment group create --resource-group product-construction-service --parameters $paramFile --name deploy

if ($bicepparamFileName -eq 'staging.bicepparam') {
    $ciResourceGroupName = 'maestro-ci-rg'
    Write-Host "Checking staging CI resource group '$ciResourceGroupName'."
    $ciResourceGroupExists = az group exists --name $ciResourceGroupName --output tsv
    if ($ciResourceGroupExists -eq 'false') {
        Write-Host 'Provisioning staging CI resources.'
        $ciTemplate = Join-Path $PSScriptRoot 'maestro-ci.bicep'
        $ciLocation = 'westus2'
        az deployment sub create --name maestro-ci --location $ciLocation --template-file $ciTemplate --parameters "location=$ciLocation"
    } elseif ($ciResourceGroupExists -eq 'true') {
        Write-Host "Resource group '$ciResourceGroupName' already exists; skipping CI resources."
    } else {
        throw [System.InvalidOperationException]::new("Could not determine whether resource group '$ciResourceGroupName' exists.")
    }
}