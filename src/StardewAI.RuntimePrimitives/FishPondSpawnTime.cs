namespace StardewAI.RuntimePrimitives
{
    /// <summary>Vanilla 1.6.15 price fallback when pond data has no configured spawn interval.</summary>
    public static class FishPondSpawnTime
    {
        public static int FromPrice(int price) =>
            price <= 30 ? 1 :
            price <= 80 ? 2 :
            price <= 120 ? 3 :
            price <= 250 ? 4 : 5;
    }
}
