namespace ChatAvi;

// These numbers also select the matching receiver in the Follow shader.
internal enum FollowPoint { Off, Head, LeftHand, RightHand }

// Player numbers are scoped to one VRChat instance. Never save them in profiles.
internal readonly record struct PlayerAttachment(int PlayerId, FollowPoint Point)
{
    internal bool Active => PlayerId > 0 && Point is >= FollowPoint.Head and <= FollowPoint.RightHand;
}
