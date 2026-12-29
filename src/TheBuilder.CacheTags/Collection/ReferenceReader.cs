using TheBuilder.CacheTags.Keys;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.PropertyEditors;
using Umbraco.Extensions;

namespace TheBuilder.CacheTags.Collection;

/// <summary>
///     The documents, media and library elements an item's published values reference, found with the reference
///     factories behind Umbraco's relations. Source values are never cached away the way converted
///     Delivery API values are, so this sees pickers, blocks and rich text on every request.
/// </summary>
internal sealed class ReferenceReader(PropertyEditorCollection editors, DataValueReferenceFactoryCollection factories)
{
    /// <param name="item">The published item, or library element.</param>
    /// <param name="culture">The request culture. A culture-variant property contributes this culture's value only.</param>
    /// <returns>The <c>content-</c>, <c>media-</c> and <c>element-</c> keys of what the values reference.</returns>
    public IEnumerable<string> Read(IPublishedElement item, string? culture)
    {
        foreach (IPublishedProperty property in item.Properties)
        {
            if (editors.TryGet(property.PropertyType.EditorAlias, out IDataEditor? editor) is false)
            {
                continue;
            }

            var value = property.PropertyType.VariesByCulture()
                ? property.GetSourceValue(culture)
                : property.GetSourceValue();
            if (value is null)
            {
                continue;
            }

            foreach (var reference in factories.GetReferences(editor, value))
            {
                if (reference.Udi is not GuidUdi udi)
                {
                    continue;
                }

                if (udi.EntityType == Umbraco.Cms.Core.Constants.UdiEntityType.Document)
                {
                    yield return CacheKeys.Content(udi.Guid);
                }
                else if (udi.EntityType == Umbraco.Cms.Core.Constants.UdiEntityType.Media)
                {
                    yield return CacheKeys.Media(udi.Guid);
                }
                else if (udi.EntityType == Umbraco.Cms.Core.Constants.UdiEntityType.Element)
                {
                    yield return CacheKeys.Element(udi.Guid);
                }
            }
        }
    }
}

