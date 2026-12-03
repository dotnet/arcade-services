targetScope = 'subscription'

param location string

resource ciResourceGroup 'Microsoft.Resources/resourceGroups@2023-07-01' = {
  name: 'maestro-ci-rg'
  location: location
}

module ciResources 'maestro-ci-resources.bicep' = {
  name: 'maestroCiResources'
  scope: ciResourceGroup
  params: {
    location: location
  }
}
