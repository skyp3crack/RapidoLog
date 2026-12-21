using RapidoLog.Application.Shipments.Commands;

namespace RapidoLog.Api.Validation;

/// <summary>Boundary validation for the public endpoints. Returns field -> messages, empty when valid.</summary>
public static class RequestValidation
{
    public const int MaxLocationLength = 200;
    public const int MaxDestinationLength = 500;
    public const int MaxReferenceLength = 100;

    public static readonly string[] AllowedWebhookStatuses = ["SUCCESS", "FAILED"];

    public static Dictionary<string, string[]> Validate(CreateShipmentCommand command)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(command.Origin) || command.Origin.Length > MaxLocationLength)
            errors[nameof(command.Origin)] = [$"Origin is required and must be at most {MaxLocationLength} characters."];

        if (string.IsNullOrWhiteSpace(command.Destination) || command.Destination.Length > MaxDestinationLength)
            errors[nameof(command.Destination)] = [$"Destination is required and must be at most {MaxDestinationLength} characters."];

        if (command.TenantId == Guid.Empty)
            errors[nameof(command.TenantId)] = ["TenantId must be a non-empty GUID."];

        return errors;
    }

    public static Dictionary<string, string[]> Validate(ProcessPaymentWebHookCommand command)
    {
        var errors = new Dictionary<string, string[]>();

        if (!IsValidReference(command.PayNetReference))
            errors[nameof(command.PayNetReference)] = ["PayNetReference is missing or malformed."];

        if (!AllowedWebhookStatuses.Contains(command.Status, StringComparer.OrdinalIgnoreCase))
            errors[nameof(command.Status)] = [$"Status must be one of: {string.Join(", ", AllowedWebhookStatuses)}."];

        return errors;
    }

    /// <summary>References are letters, digits and hyphens only (e.g. PAYNET-3F9A...).</summary>
    public static bool IsValidReference(string? reference) =>
        !string.IsNullOrWhiteSpace(reference) &&
        reference.Length <= MaxReferenceLength &&
        reference.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
