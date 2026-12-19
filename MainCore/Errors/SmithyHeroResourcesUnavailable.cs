namespace MainCore.Errors
{
    public sealed class SmithyHeroResourcesUnavailable() :
        Error("Hero resources or storage capacity cannot cover the Smithy upgrade.");
}
