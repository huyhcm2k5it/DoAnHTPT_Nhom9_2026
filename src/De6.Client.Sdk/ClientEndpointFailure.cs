using System.Net.Sockets;
using System.Security.Authentication;
namespace De6.Client.Sdk;
public sealed record ClientEndpointFailure(int NodeId, string Code)
{
    public static string Classify(Exception error) => error switch
    {
        UnauthorizedAccessException => "AUTH_REJECTED_OR_OWNER_MISMATCH",
        AuthenticationException => "TLS_VALIDATION_FAILED",
        OperationCanceledException or TimeoutException => "TIMEOUT",
        SocketException or IOException => "CONNECT_FAILED",
        InvalidDataException => "DATASET_OR_PROTOCOL_ERROR",
        _ => "PROTOCOL_ERROR"
    };
}
