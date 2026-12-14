namespace Domain.Common;

public enum AssetMovementType
{
    Received,
    Transferred,
    Issued,
    Returned,
    Disposed,
    /// <summary>
    /// Asset was registered by an Opening Balance document. This is distinct from
    /// <see cref="Received"/> (which is reserved for Receiving documents) and is what
    /// <c>v_asset_current_status</c> consults when computing status for assets created at
    /// initialization time (PRD §6.9, D-OPEN-02). Recorded with the opening document as
    /// <c>document_id</c>; the asset enters the warehouse's stock immediately at <c>InStock</c>.
    /// </summary>
    OpeningRegistered,
    /// <summary>Registration reversed by a posted Receiving or Opening reversal.</summary>
    RegistrationReversed
}
