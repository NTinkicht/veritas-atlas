using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Application.Interfaces;
using VeritasAtlas.Domain.Provenance;
using VeritasAtlas.Infrastructure.Extensions;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// #502 (VER-P0-14 residual gap 1): the legacy ConfidenceService wrote a hard-coded 0.75 / High score, which is
/// falsely precise. The only confidence surface is the verified coarse <see cref="ConfidenceLabeler"/>; no
/// "*ConfidenceService" type may come back in the application or infrastructure layers.
/// </summary>
[TestClass]
public sealed class LegacyConfidenceServiceRemovedTests
{
    [TestMethod]
    public void NoConfidenceServiceTypeExistsInApplicationOrInfrastructure()
    {
        var assemblies = new[] { typeof(IClaimEvidenceValidationService).Assembly, typeof(ServiceCollectionExtensions).Assembly };
        var offenders = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t.Name.EndsWith("ConfidenceService", StringComparison.Ordinal))
            .Select(t => t.FullName)
            .ToList();
        CollectionAssert.AreEqual(Array.Empty<string>(), offenders);
    }
}
