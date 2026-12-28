namespace BlazorShop.Application.Mapping
{
    internal static class MappingCollections
    {
        // A missing collection maps to an empty list, and null elements stay in place.
        public static List<TDestination> MapToList<TSource, TDestination>(
            this IEnumerable<TSource>? source,
            Func<TSource, TDestination> map)
        {
            return source is null ? [] : source.Select(map).ToList();
        }
    }
}
