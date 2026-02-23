using System.Collections.Generic;

namespace UrdabrumSync.Models.Snapshot
{
    public class ConfigurationsRecordV1
    {
        public List<ConfigurationMapItemV1> Mappings { get; set; } = new List<ConfigurationMapItemV1>();
    }

    public class ConfigurationMapItemV1
    {
        public string Name { get; set; }
        public int Index { get; set; }
    }
}
