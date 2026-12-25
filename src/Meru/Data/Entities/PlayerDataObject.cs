namespace Meru.Data.Entities;

/// <summary>
/// One game data object (IDataObject union member) owned by a player, as the client sees it in
/// /api/data/user and in the Present/Deleted lists. Tag = union key, ObjectId = first field (Id),
/// Payload = MessagePack of the object's field array.
/// </summary>
public sealed class PlayerDataObject
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public int Tag { get; set; }
    public long ObjectId { get; set; }
    public byte[] Payload { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
