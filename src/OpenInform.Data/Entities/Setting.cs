namespace OpenInform.Data.Entities;

// Key-value controller state that must survive restarts: values minted on
// first use (the identity key pushed as unifi.key, per-site anonymous ids)
// live here so every provision push stays stable across reboots.
public class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
