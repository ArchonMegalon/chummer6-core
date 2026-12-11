using Chummer.Contracts.Characters;
using P = Chummer.Application.Characters.CharacterCreationSourcebookSelectionProjection;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    [ThreadStatic] private static CaptureProjections2354? captureProjections2354;

    // Native first-use reconstructs the same catalog through independent source
    // captures. Lend only pure projections to this synchronous stack. Resolvers,
    // captures, execution reports, owner leases and receipt admission stay fresh.
    internal static IDisposable BeginCaptureProjections2354()
        => captureProjections2354 = new CaptureProjections2354(captureProjections2354);

    private sealed class CaptureProjections2354(CaptureProjections2354? previous) : IDisposable
    {
        private const int MaximumKeyCharacters = 4 * 1024 * 1024;
        private readonly int thread = Environment.CurrentManagedThreadId;
        private bool disposed;
        private string? vehicleKey;
        private CharacterVehicleWorkshopCatalog? vehicle;
        private string? sourcebookKey;
        private P.Result? sourcebooks;
        internal bool IsCurrent => !disposed && thread == Environment.CurrentManagedThreadId
            && ReferenceEquals(captureProjections2354, this);

        // Full ordinal input equality, never a caller's advertised digest alone.
        // One entry per projection bounds memory; a changed input evicts the old
        // observation immediately. The key is captured after ordinary source reads.
        internal bool TryVehicle(string key, out CharacterVehicleWorkshopCatalog value)
        {
            value = null!;
            if (!IsCurrent) return false;
            if (vehicleKey == key && vehicle is not null) { value = vehicle; return true; }
            vehicleKey = null; vehicle = null;
            return false;
        }

        internal void RememberVehicle(string key, CharacterVehicleWorkshopCatalog value)
        {
            if (!IsCurrent || key.Length > MaximumKeyCharacters) return;
            vehicleKey = key; vehicle = value;
        }

        internal bool TrySourcebooks(string key, out P.Result value)
        {
            value = null!;
            if (!IsCurrent) return false;
            if (sourcebookKey == key && sourcebooks is not null) { value = sourcebooks; return true; }
            sourcebookKey = null; sourcebooks = null;
            return false;
        }

        internal void RememberSourcebooks(string key, P.Result value)
        {
            if (!IsCurrent || key.Length > MaximumKeyCharacters) return;
            sourcebookKey = key; sourcebooks = value;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            vehicleKey = null; vehicle = null;
            sourcebookKey = null; sourcebooks = null;
            captureProjections2354 = previous;
        }
    }
}
