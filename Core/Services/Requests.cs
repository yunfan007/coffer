using Coffer.Core.IO;

namespace Coffer.Core.Services;

public sealed record EncryptRequest(
    string InputPath,
    string OutputDirectory,
    string Password,
    DateTime ExpiresAt,
    bool NeverExpires = false,
    CollisionPolicy Collision = CollisionPolicy.Rename);

public sealed record DecryptRequest(
    string InputPath,
    string OutputDirectory,
    string Password,
    CollisionPolicy Collision = CollisionPolicy.Rename);
