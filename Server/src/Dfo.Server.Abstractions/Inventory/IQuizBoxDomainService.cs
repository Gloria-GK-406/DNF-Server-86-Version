using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public interface IQuizBoxDomainService
{
    ValueTask<int?> OpenAsync(SelectedSessionIdentity session, short slot, int item, CancellationToken ct);
    ValueTask<QuizSettlement> AnswerAsync(SelectedSessionIdentity session, BusinessSlot slot, short wireSlot,
        int item, int answer, IEffectFootprintRecorder footprint, CancellationToken ct);
}

public sealed record QuizSettlement(OpeningInventoryReceipt Receipt, bool Correct, int Pool);
