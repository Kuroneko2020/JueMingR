using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace JueMingR.Features.Processing
{
    // IDs survive language changes. Names only retain legacy entries which
    // have not yet matched a localized catalog, never an editable second list.
    public sealed class ProcessingOptions
    {
        public bool Enabled {get;}
        public IReadOnlyList<string> Names {get;}
        public IReadOnlyList<int> Prefixes {get;}
        public ProcessingOptions(bool enabled=false,IEnumerable<string> names=null,IEnumerable<int> prefixes=null)
        {
            var values=(names??Enumerable.Empty<string>()).ToArray();
            if(values.Length>256 || values.Any(s=>string.IsNullOrWhiteSpace(s) || s.Length>128 || s!=s.Trim() || s.Any(char.IsControl)) || values.Distinct(StringComparer.Ordinal).Count()!=values.Length)
                throw new ArgumentException("Invalid complete prefix names.");
            var ids=(prefixes??Enumerable.Empty<int>()).ToArray();
            if(ids.Any(id=>id<1 || id>97) || ids.Distinct().Count()!=ids.Length)throw new ArgumentException("Invalid prefix IDs.");
            Prefixes=Array.AsReadOnly(ids);
            Enabled=enabled;Names=new ReadOnlyCollection<string>(values);
        }
    }
}
