namespace Oadm.Sites.Transport;

/// <summary>What a site node says when its links hold many slow uploads at once (docs/spec/sites.md, Large transfers).</summary>
public static class LargeTransfers
{
    /// <summary>In the feature list of the node's Hello; a node without it gets few large transfers at a time.</summary>
    public const string Feature = "large-transfers";
}
