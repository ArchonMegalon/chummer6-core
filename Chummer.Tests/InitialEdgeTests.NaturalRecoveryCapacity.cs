using System.IO;
using System.Text.Json;
using Chummer.Application.Session;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class InitialEdgeTests
{
    [TestMethod]
    public void Recovery_archive_preserves_space_for_unresolved_reservations_before_publication()
    {
        using var fixture = new ReservationResolutionFixture();
        var review = fixture.InterruptReserve();
        long prepared = new FileInfo(fixture.ArchivePath).Length;
        using (var cold = fixture.Open())
        {
            var resolved = cold.Resolve(review);
            Assert.IsNull(resolved.Failure, resolved.Failure?.Code);
        }
        // Measure the actual terminal change written by the store, including the
        // property name and punctuation. The archive digest stays fixed-width.
        int growth = checked((int)(new FileInfo(fixture.ArchivePath).Length - prepared));
        int ack = JsonSerializer.SerializeToUtf8Bytes(new { JournalAcknowledged = true }, SessionPlayEncoding.Json).Length - 1;
        const int limit = 16 * 1024 * 1024;
        Assert.IsTrue(growth > ack);
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth, 1, 1, limit));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth + 1, 1, 1, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit, 0, 0, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - 2 * growth - ack, 3, 2, limit));
        Assert.IsFalse(FileWorkspaceStore.RecoveryArchiveFits5472(limit - 2 * growth - ack + 1, 3, 2, limit));
        Assert.IsTrue(FileWorkspaceStore.RecoveryArchiveFits5472(limit - growth - ack, 2, 1, limit));
    }
}
