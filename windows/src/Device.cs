using System;

namespace CamFinder
{
    /// <summary>One discovered device on the wire.</summary>
    public class Device
    {
        public string Ip = "";
        public string Mac = "";
        public string Vendor = "";       // full IEEE name from OUI
        public string Brand = "";        // short brand for the grid (from OUI and/or which protocol answered)
        public string Model = "";
        public string Name = "";         // hostname / friendly name
        public string Serial = "";
        public int HttpPort = 80;
        public string Mask = "";
        public string Gateway = "";
        public string OnvifXAddr = "";   // ONVIF device service URL if found by WS-Discovery
        public bool Activated = true;    // Hikvision: false = needs activation (no password set yet)
        public string Source = "";       // which probe found it: ONVIF / SADP / Dahua / DVRIP / Xiongmai / ARP
        public string Type = "";         // Camera / Printer / Access control / … — DeviceTypes rules (devicetypes.json)
        public string Info = "";         // text the device told us about itself (web title, UPnP, SNMP, Bonjour) — for the type rules
        public string UpnpLocation = ""; // UPnP description URL from the SSDP reply

        // Filled by the password lookup (Details.Fill): number of video heads/channels, and per head the
        // camera-declared snapshot and RTSP addresses (ONVIF). Index 0 = head 1. Entries may be "".
        public int Heads = 0;
        public System.Collections.Generic.List<string> SnapshotUris = new System.Collections.Generic.List<string>();
        public System.Collections.Generic.List<string> StreamUris = new System.Collections.Generic.List<string>();
        // Credentials the camera rejected ("user\npass") — don't retry them (Hik/Dahua lock out after a few).
        public string AuthFailedCreds = "";
        // Credentials the details lookup already ran with, so it isn't repeated needlessly.
        public string DetailsCreds = "";

        // Identity for dedupe/rows is the IP: every kept device has one (Upsert drops blank-IP hits), and it
        // stays constant as later passes fill in the MAC — so a camera first seen MAC-less (ONVIF, mDNS, SSDP)
        // and later MAC-resolved updates its existing row instead of spawning a duplicate.
        public string Key
        {
            get
            {
                if (!string.IsNullOrEmpty(Ip)) return "I:" + Ip;
                return "M:" + Mac.ToUpperInvariant();
            }
        }

        /// <summary>Merge another sighting of (probably) the same device into this one, filling blanks.</summary>
        public void MergeFrom(Device o)
        {
            if (string.IsNullOrEmpty(Ip)) Ip = o.Ip;
            if (string.IsNullOrEmpty(Mac)) Mac = o.Mac;
            if (string.IsNullOrEmpty(Model)) Model = o.Model;
            if (string.IsNullOrEmpty(Name)) Name = o.Name;
            if (string.IsNullOrEmpty(Serial)) Serial = o.Serial;
            if (string.IsNullOrEmpty(Mask)) Mask = o.Mask;
            if (string.IsNullOrEmpty(Gateway)) Gateway = o.Gateway;
            if (string.IsNullOrEmpty(OnvifXAddr)) OnvifXAddr = o.OnvifXAddr;
            if (string.IsNullOrEmpty(UpnpLocation)) UpnpLocation = o.UpnpLocation;
            if (!string.IsNullOrEmpty(o.Info) && (Info ?? "").IndexOf(o.Info, StringComparison.Ordinal) < 0) Info = ((Info ?? "") + " " + o.Info).Trim();
            if (!o.Activated) Activated = false;
            if (!string.IsNullOrEmpty(o.Source) &&
                (string.IsNullOrEmpty(Source) || !Source.Contains(o.Source)))
                Source = string.IsNullOrEmpty(Source) ? o.Source : Source + "+" + o.Source;
            // Prefer a protocol-declared brand over nothing; OUI brand is filled later.
            if (string.IsNullOrEmpty(Brand)) Brand = o.Brand;
            if (string.IsNullOrEmpty(Type)) Type = o.Type;
            if (o.Heads > Heads) Heads = o.Heads;
            if (SnapshotUris.Count == 0 && o.SnapshotUris.Count > 0) SnapshotUris = o.SnapshotUris;
            if (StreamUris.Count == 0 && o.StreamUris.Count > 0) StreamUris = o.StreamUris;
        }

        public void FillVendorFromMac()
        {
            if (!string.IsNullOrEmpty(Mac))
            {
                Vendor = Oui.Vendor(Mac);
                string sb = Oui.ShortBrand(Vendor);
                if (!string.IsNullOrEmpty(sb)) Brand = sb;   // OUI brand is authoritative when we have the MAC
            }
            if (string.IsNullOrEmpty(Brand)) Brand = GuessBrand();   // off-subnet (no MAC): fall back to protocol/model
        }

        // When the camera is off-subnet we have no MAC to look up, so name the maker from the model prefix
        // or the discovery protocol that answered. Best-guess, clearly good enough for the grid.
        private string GuessBrand()
        {
            string m = (Model ?? "").ToUpperInvariant();
            if (m.StartsWith("HC3")) return "Honeywell";   // Honeywell 30/35 series
            if (m.StartsWith("DS-")) return "Hikvision";
            if (!string.IsNullOrEmpty(Source))
            {
                if (Source.Contains("SADP")) return "Hikvision";
                if (Source.Contains("Dahua") || Source.Contains("DVRIP")) return "Dahua";
                if (Source.Contains("Xiongmai")) return "Xiongmai";
            }
            return "";
        }
    }
}
