namespace Application.DTOs.Documents;

// Feature 11: legal hold, archive and delete (05-api). Reasons travel in DocumentReasonRequest.

/// <summary>LH9: for a hold officer who can't open the document and types its reference.</summary>
public sealed record HoldByReferenceRequest(string? Reference, string? Reason);

/// <summary>Nothing else about the document is said.</summary>
public sealed record HoldByReferenceResponse(string Reference, bool OnHold);

/// <summary>What a permanent delete destroys, from which day, and the hold that stops it.</summary>
public sealed record DocumentDeletePreview(int Versions, long SizeBytes, DateOnly DeleteAvailableFrom, DocumentHoldInfo? LegalHold);

public sealed record DeleteDocumentRequest(string? ConfirmReference, string? Password, string? Reason);
