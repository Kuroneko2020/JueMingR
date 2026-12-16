using System;
using System.Collections.Generic;
using System.Linq;
using JueMingR.Features.Processing;
using Terraria;
using Terraria.Localization;

namespace JueMingR.TerrariaHost.Processing
{
    // Only a v1 name requires localization. Resolve every exact namesake;
    // after migration, two identical labels remain independently selectable.
    internal sealed class ReforgeTargets
    {
        private readonly HostProcessing host;
        private ProcessingOptions source,resolved;
        private GameCulture culture;
        internal ReforgeTargets(HostProcessing host){this.host=host;}
        internal ProcessingOptions Current
        {
            get
            {
                var selection=host.Settings[2].Selection;
                if(selection.Names.Count==0)return selection;
                if(ReferenceEquals(selection,source) && ReferenceEquals(culture,Language.ActiveCulture))return resolved;
                var ids=new HashSet<int>(selection.Prefixes);
                var unknown=new List<string>();
                foreach(string name in selection.Names)
                {
                    bool found=false;
                    for(int id=1;id<Lang.prefix.Length;id++)
                        if(string.Equals(name,Lang.prefix[id]?.Value,StringComparison.OrdinalIgnoreCase))
                        {ids.Add(id);found=true;}
                    if(!found)unknown.Add(name);
                }
                source=selection;culture=Language.ActiveCulture;
                return resolved=new ProcessingOptions(selection.Enabled,unknown,ids);
            }
        }
        internal bool Matches(Item item) => Current.Prefixes.Contains(item.prefix);
        internal ProcessingOptions WithEnabled(bool value)
        {
            var current=Current;
            return new ProcessingOptions(value,current.Names,current.Prefixes);
        }
        internal void Toggle(int id)
        {
            var current=Current;
            var ids=current.Prefixes.ToList();
            if(!ids.Remove(id))ids.Add(id);
            host.Settings[2].Select(new ProcessingOptions(current.Enabled,current.Names,ids));
        }
    }
}
