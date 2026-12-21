// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using AwesomeAssertions;
using Microsoft.DotNet.ProductConstructionService.Client;
using NUnit.Framework;

namespace Microsoft.DotNet.Darc.Tests;

[TestFixture]
public class PcsApiFactoryTests
{
    [Test]
    public void AnonymousClientDefaultsToProductionMaestro()
    {
        var client = PcsApiFactory.GetAnonymous();

        client.Should().NotBeNull();
        client.Options.BaseUri.Should().Be(new Uri(ProductConstructionServiceApiOptions.ProductionMaestroUri));
    }
}
