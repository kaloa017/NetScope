using System;
using System.Collections.Generic;

namespace NetScope
{
    static class Classifier
    {
        public const string Web = "Web browsing", Streaming = "Streaming & media", Gaming = "Gaming",
            Comms = "Chat & calls", System = "System & updates", Telemetry = "Telemetry & ads",
            Cloud = "Cloud storage & sync", Social = "Social media", AI = "AI services", Email = "Email",
            Dns = "Name lookup (DNS)", Remote = "Remote access", Vpn = "VPN & tunnels", Files = "File sharing & P2P",
            Local = "Local network", Dev = "Developer tools", Security = "Security & certificates", Other = "Other";

        static readonly Dictionary<int, string> Tcp = new Dictionary<int, string>
        {
            {20,"FTP-data"},{21,"FTP"},{22,"SSH"},{23,"Telnet"},{25,"SMTP"},{53,"DNS"},{80,"HTTP"},{88,"Kerberos"},
            {110,"POP3"},{135,"MS-RPC"},{139,"NetBIOS"},{143,"IMAP"},{389,"LDAP"},{443,"HTTPS"},{445,"SMB"},
            {465,"SMTPS"},{587,"SMTP"},{636,"LDAPS"},{853,"DNS-over-TLS"},{873,"rsync"},{993,"IMAPS"},{995,"POP3S"},
            {1194,"OpenVPN"},{1433,"MSSQL"},{1723,"PPTP"},{1883,"MQTT"},{2049,"NFS"},{3074,"Xbox Live"},
            {3306,"MySQL"},{3389,"RDP"},{4070,"Spotify"},{5060,"SIP"},{5061,"SIP-TLS"},{5222,"XMPP"},
            {5228,"Google Play"},{5432,"PostgreSQL"},{5900,"VNC"},{5938,"TeamViewer"},{6379,"Redis"},
            {6667,"IRC"},{7070,"AnyDesk"},{8080,"HTTP-alt"},{8443,"HTTPS-alt"},{8883,"MQTT-TLS"},
            {9418,"Git"},{8008,"Google Cast"},{8009,"Google Cast"},{1400,"Sonos"},{7000,"AirPlay"},{5357,"WSD"},{27017,"MongoDB"},{6881,"BitTorrent"}
        };

        static readonly Dictionary<int, string> Udp = new Dictionary<int, string>
        {
            {53,"DNS"},{67,"DHCP"},{68,"DHCP"},{69,"TFTP"},{123,"NTP"},{137,"NetBIOS"},{138,"NetBIOS"},
            {161,"SNMP"},{443,"QUIC"},{500,"IPsec"},{514,"Syslog"},{546,"DHCPv6"},{547,"DHCPv6"},{853,"DNS-over-QUIC"},
            {1194,"OpenVPN"},{1701,"L2TP"},{1900,"SSDP"},{3074,"Xbox Live"},{3478,"STUN/TURN"},{3479,"STUN/TURN"},
            {3480,"STUN/TURN"},{3481,"STUN/TURN"},{3702,"WS-Discovery"},{4500,"IPsec NAT-T"},{5004,"RTP"},
            {5060,"SIP"},{5353,"mDNS"},{5355,"LLMNR"},{6881,"BitTorrent"},{19302,"STUN"},{51820,"WireGuard"},
            {41641,"Tailscale"}
        };

        static readonly HashSet<string> PortCategoryLocks = new HashSet<string>
        { "DNS","DNS-over-TLS","DNS-over-QUIC","SMTP","SMTPS","IMAP","IMAPS","POP3","POP3S","SSH","RDP","VNC","TeamViewer",
          "AnyDesk","Telnet","OpenVPN","WireGuard","IPsec","IPsec NAT-T","L2TP","PPTP","Tailscale","SMB","FTP","FTP-data",
          "BitTorrent","NTP","rsync","NFS","Git" };

        public static string Service(byte proto, int localPort, int remotePort, char initiator)
        {
            switch (proto)
            {
                case 1: return "ICMP";
                case 58: return "ICMPv6";
                case 2: return "IGMP";
                case 47: return "GRE";
                case 50: return "IPsec ESP";
            }
            var table = proto == 6 ? Tcp : proto == 17 ? Udp : null;
            if (table == null) return "IP proto " + proto;
            string s;
            // The service port is normally the remote one for outbound connections, the local one for inbound.
            int first = initiator == 'I' ? localPort : remotePort;
            int second = initiator == 'I' ? remotePort : localPort;
            if (table.TryGetValue(first, out s)) return s;
            if (table.TryGetValue(second, out s)) return s;
            if (proto == 17 && remotePort >= 27000 && remotePort <= 27100) return "Steam game";
            if (proto == 17 && ((remotePort >= 50000 && remotePort <= 50100) || (remotePort >= 19294 && remotePort <= 19344))) return "RTC media";
            if (proto == 6 && (remotePort >= 6881 && remotePort <= 6889)) return "BitTorrent";
            return (proto == 6 ? "TCP " : "UDP ") + (initiator == 'I' ? localPort : remotePort);
        }

        // Host suffix/substring → category. Checked in order; first hit wins.
        static readonly string[][] HostRules =
        {
            new[]{AI, "anthropic.com","claude.ai","claude.com","openai.com","chatgpt.com","oaiusercontent.com","gemini.google.com","perplexity.ai","copilot.microsoft.com","mistral.ai","huggingface.co"},
            new[]{Telemetry, "doubleclick.net","googlesyndication.com","google-analytics.com","googletagmanager.com","googleadservices.com",
                "adservice.google","app-measurement.com","vortex.data.microsoft.com","events.data.microsoft.com","telemetry","browser.events.data",
                "scorecardresearch.com","adnxs.com","criteo.","taboola.com","outbrain.com","hotjar.com","segment.io","segment.com","mixpanel.com",
                "amplitude.com","sentry.io","nr-data.net","newrelic.com","appsflyer.com","adjust.com","branch.io","demdex.net","omtrdc.net",
                "adsrvr.org","rubiconproject.com","pubmatic.com","casalemedia.com","amazon-adsystem.com","ads.linkedin.com","analytics.",
                "metrics.","stats.","clarity.ms","bat.bing.com","datadoghq","crashlytics","firebaselogging","ads.","adsystem","pixel."},
            new[]{Security, "ocsp.","crl.","pki.goog","digicert.com","letsencrypt.org","lencr.org","sectigo.com","globalsign.","usertrust.com",
                "smartscreen","wd.microsoft.com","defender.microsoft","malwarebytes","avast.com","avg.com","kaspersky","bitdefender","eset.com"},
            new[]{Dns, "dns.google","cloudflare-dns.com","one.one.one.one","dns.quad9.net","doh.","dns.nextdns.io","dns.adguard","mozilla.cloudflare-dns"},
            new[]{Streaming, "googlevideo.com","youtube.com","ytimg.com","youtu.be","nflxvideo.net","nflxso.net","netflix.com","nflximg","ttvnw.net",
                "twitch.tv","jtvnw.net","spotify.com","scdn.co","spotifycdn","pscdn.co","hulu","disneyplus","dssott.com","bamgrid.com","primevideo",
                "aiv-cdn.net","aiv-delivery","media-amazon","vimeo","vimeocdn","soundcloud","sndcdn","deezer","tidal.com","dazn","hbomax","max.com",
                "crunchyroll","plex.tv","kick.com","music.apple","itunes","pandora.com","dailymotion","dmcdn","bilibili","tv2.dk","drtv","viaplay"},
            new[]{Gaming, "steampowered.com","steamcommunity.com","steamcontent.com","steamserver.net","steamstatic.com","valvesoftware.com",
                "epicgames.com","epicgames.dev","unrealengine.com","riotgames.com","leagueoflegends.com","riotcdn","battle.net","blizzard.com",
                "xboxlive.com","xbox.com","playstation.net","playstation.com","ea.com","origin.com","ubisoft","uplay","roblox.com","rbxcdn.com",
                "minecraft.net","mojang.com","gog.com","faceit.com","nintendo.net","rockstargames.com","bethesda.net","pubg","fortnite","valorant"},
            new[]{Comms, "discord.com","discordapp.com","discordapp.net","discord.gg","discord.media","whatsapp.net","whatsapp.com","telegram.org",
                "t.me","signal.org","slack.com","slack-edge.com","teams.microsoft.com","teams.live.com","skype.com","zoom.us","zoom.com","webex.com",
                "messenger.com","viber.com","line.me","wire.com","element.io","matrix.org","meet.google.com","hangouts","facetime"},
            new[]{Social, "facebook.com","facebook.net","fbcdn.net","fbsbx.com","instagram.com","cdninstagram.com","twitter.com","twimg.com","x.com",
                "tiktok.com","tiktokcdn","tiktokv.com","byteoversea","ibytedtos","musical.ly","reddit.com","redditmedia.com","redd.it","redditstatic",
                "linkedin.com","licdn.com","snapchat.com","sc-cdn.net","pinterest.com","pinimg.com","tumblr.com","threads.net","bsky.app","mastodon"},
            new[]{Cloud, "dropbox.com","dropboxapi.com","onedrive.com","onedrive.live.com","1drv.com","sharepoint.com","storage.live.com","icloud.com",
                "apple-cloudkit.com","drive.google.com","docs.google.com","googleusercontent.com","s3.amazonaws.com","blob.core.windows.net",
                "backblaze","mega.nz","mega.co.nz","box.com","boxcloud.com","pcloud.com","wetransfer.com","nextcloud","syncthing"},
            new[]{Dev, "github.com","githubusercontent.com","githubassets.com","github.io","gitlab.com","bitbucket.org","npmjs.org","npmjs.com",
                "pypi.org","pythonhosted.org","nuget.org","docker.io","docker.com","visualstudio.com","vscode","vsassets","stackoverflow.com",
                "jetbrains.com","crates.io","rubygems.org","maven.org","golang.org","go.dev","unpkg.com","jsdelivr.net","cdnjs"},
            new[]{System, "windowsupdate.com","update.microsoft.com","delivery.mp.microsoft.com","msftconnecttest.com",
                "msftncsi.com","wns.windows.com","notify.windows.com","login.live.com","login.microsoftonline.com","settings-win.data.microsoft.com",
                "time.windows.com","ntp.","pool.ntp.org","msedge.net","edge.microsoft.com","displaycatalog","storeedgefd","apple.com",
                "mzstatic.com","connectivitycheck","nvidia.com","amd.com","intel.com","logitech","microsoft.com","windows.com","live.com","office.com","office.net"},
        };

        static readonly Dictionary<string, string> ProcRules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"steam.exe",Gaming},{"steamwebhelper.exe",Gaming},{"steamservice.exe",Gaming},{"EpicGamesLauncher.exe",Gaming},
            {"Battle.net.exe",Gaming},{"RiotClientServices.exe",Gaming},{"EADesktop.exe",Gaming},{"GalaxyClient.exe",Gaming},
            {"spotify.exe",Streaming},{"vlc.exe",Streaming},{"Plex.exe",Streaming},
            {"discord.exe",Comms},{"Teams.exe",Comms},{"ms-teams.exe",Comms},{"Zoom.exe",Comms},{"slack.exe",Comms},
            {"Telegram.exe",Comms},{"WhatsApp.exe",Comms},{"Signal.exe",Comms},{"Skype.exe",Comms},
            {"OneDrive.exe",Cloud},{"Dropbox.exe",Cloud},{"GoogleDriveFS.exe",Cloud},{"iCloudDrive.exe",Cloud},
            {"svchost.exe",System},{"System",System},{"MsMpEng.exe",Security},{"MpDefenderCoreService.exe",Security},
            {"TiWorker.exe",System},{"MoUsoCoreWorker.exe",System},{"wuauclt.exe",System},{"SearchHost.exe",System},
            {"WmiPrvSE.exe",System},{"lsass.exe",System},{"backgroundTaskHost.exe",System},{"smartscreen.exe",Security},
            {"qbittorrent.exe",Files},{"uTorrent.exe",Files},{"BitTorrent.exe",Files},{"transmission-qt.exe",Files},
            {"claude.exe",AI},{"ChatGPT.exe",AI},
            {"git.exe",Dev},{"git-remote-https.exe",Dev},{"node.exe",Dev},{"Code.exe",Dev},{"devenv.exe",Dev},{"python.exe",Dev},
            {"chrome.exe",Web},{"msedge.exe",Web},{"firefox.exe",Web},{"brave.exe",Web},{"opera.exe",Web},{"vivaldi.exe",Web},
            {"openvpn.exe",Vpn},{"wireguard.exe",Vpn},{"tailscaled.exe",Vpn},{"nordvpn-service.exe",Vpn},{"protonvpn.exe",Vpn},
            {"OUTLOOK.EXE",Email},{"thunderbird.exe",Email},{"olk.exe",Email},
        };

        static readonly string[][] OrgRules =
        {
            new[]{Streaming, "netflix","spotify","twitch"},
            new[]{Gaming, "valve","riot games","blizzard","electronic arts","epic games","sony interactive","roblox","ubisoft","nintendo"},
            new[]{Social, "facebook","meta platforms","tiktok","bytedance","twitter","snap inc","reddit"},
            new[]{Comms, "discord","zoom video","whatsapp","telegram"},
            new[]{AI, "anthropic","openai"},
            new[]{Cloud, "dropbox"},
        };

        static string ServiceCategory(string svc)
        {
            switch (svc)
            {
                case "DNS": case "DNS-over-TLS": case "DNS-over-QUIC": case "mDNS": case "LLMNR": return Dns;
                case "SMTP": case "SMTPS": case "IMAP": case "IMAPS": case "POP3": case "POP3S": return Email;
                case "SSH": case "RDP": case "VNC": case "TeamViewer": case "AnyDesk": case "Telnet": return Remote;
                case "OpenVPN": case "WireGuard": case "IPsec": case "IPsec NAT-T": case "IPsec ESP": case "L2TP": case "PPTP": case "GRE": case "Tailscale": return Vpn;
                case "SMB": case "FTP": case "FTP-data": case "BitTorrent": case "NFS": case "rsync": case "TFTP": return Files;
                case "NTP": case "DHCP": case "DHCPv6": case "Kerberos": case "LDAP": case "LDAPS": case "MS-RPC": case "NetBIOS": return System;
                case "Steam game": case "Xbox Live": return Gaming;
                case "STUN/TURN": case "STUN": case "SIP": case "SIP-TLS": case "RTP": case "RTC media": case "XMPP": return Comms;
                case "Spotify": return Streaming;
                case "Git": return Dev;
                case "Google Play": return System;
                case "ICMP": case "ICMPv6": case "IGMP": return System;
            }
            return null;
        }

        public static string Category(Flow f)
        {
            if (f.Geo != null && f.Geo.IsLocal)
            {
                if (f.Service == "DNS") return Dns;
                return Local;
            }
            string bySvc = ServiceCategory(f.Service);
            if (bySvc != null && PortCategoryLocks.Contains(f.Service)) return bySvc;

            string host = f.Host;
            if (!string.IsNullOrEmpty(host))
            {
                foreach (var rule in HostRules)
                    for (int i = 1; i < rule.Length; i++)
                    {
                        string pat = rule[i];
                        if (pat.EndsWith(".") || pat.StartsWith("."))
                        {
                            if (host.StartsWith(pat) || host.Contains("." + pat)) return rule[0];
                        }
                        else if (host == pat || host.EndsWith("." + pat) || (pat.IndexOf('.') < 0 && host.Contains(pat)))
                            return rule[0];
                    }
            }
            if (bySvc != null) return bySvc;

            string proc = f.Proc != null ? f.Proc.Name : null;
            string byProc = null;
            if (proc != null) ProcRules.TryGetValue(proc, out byProc);
            // Browsers are generic; prefer network owner hints over "browser = web"
            if (byProc != null && byProc != Web && byProc != System) return byProc;

            if (f.Asn != null && f.Asn.Org.Length > 0)
            {
                string org = f.Asn.Org.ToLowerInvariant();
                foreach (var rule in OrgRules)
                    for (int i = 1; i < rule.Length; i++)
                        if (org.Contains(rule[i])) return rule[0];
            }
            if (byProc != null) return byProc;
            if (f.Service == "HTTPS" || f.Service == "HTTP" || f.Service == "QUIC" || f.Service == "HTTP-alt" || f.Service == "HTTPS-alt") return Web;
            return Other;
        }
    }
}
