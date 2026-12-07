namespace De6.Contracts;

// Process-local admission stamp, never serialized into commands, events or manifests.
// A recovery activation may retain epoch/leader; Generation still invalidates old work.
public readonly record struct ServingAuthorityStamp(long Generation, long Epoch, int LeaderId)
{
    public AcceptedAuthority Authority => new(Epoch, LeaderId);
}

public interface IServingGenerationGate
{
    IDisposable EnterAdmittedPrimary(ServingAuthorityStamp stamp, long expectedNextIndex);
}
