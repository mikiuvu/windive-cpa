using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

// Windows-only credential store for the CPA build. Never export the key via environment or argv.
internal static class CpaConnection
{
    static string StorePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Windive-CPA", "connection.bin");
    static readonly byte[] Purpose = "Windive-CPA.windows.v1"u8.ToArray();
    internal static Uri? Signal { get; private set; }
    static string? secret;
    internal static string? Binding;
    internal static bool Enabled => Signal != null;
    internal static bool Changed { get; private set; }
    internal static Uri Normalize(string input)
    {
        string s=input.Trim().TrimEnd('/');
        if(!s.Contains("://")) s="https://"+s;
        if(s.Any(c => char.IsWhiteSpace(c) || c is '@' or (char)92 or '?' or '#' or '%') ||
           !Uri.TryCreate(s,UriKind.Absolute,out var u) || u.Scheme!="https" || u.IsLoopback ||
           u.HostNameType!=UriHostNameType.Dns || !u.IdnHost.Contains('.') || !string.IsNullOrEmpty(u.UserInfo) ||
           u.AbsolutePath is not ("/" or "/v1" or "/v1/skydive") ||
           u.IdnHost.TrimEnd('.').Equals("chatgpt.com", StringComparison.OrdinalIgnoreCase))
            throw new FormatException();
        return new UriBuilder("https",u.IdnHost,u.IsDefaultPort?-1:u.Port,"/v1/skydive").Uri;
    }
    static bool ValidKey(string key) => key.Length is >0 and <=512 && key.All(c=> c>32 && c<127);
    static string[]? Load()
    {
        try
        {
            if(!File.Exists(StorePath))return null;
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(StorePath),Purpose,DataProtectionScope.CurrentUser);
            try
            {
                var fields=JsonSerializer.Deserialize<string[]>(bytes);
                if(fields?.Length==2 && ValidKey(fields[1]) && Normalize(fields[0]).AbsoluteUri==fields[0]) return fields;
            }
            finally{CryptographicOperations.ZeroMemory(bytes);}
        }
        catch(Exception) { }
        return null;
    }
    static void Save(Uri uri,string key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{uri.AbsoluteUri,key});
        var tmp=StorePath+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(tmp,ProtectedData.Protect(bytes,Purpose,DataProtectionScope.CurrentUser));
            File.Move(tmp,StorePath,true);
        }
        finally{CryptographicOperations.ZeroMemory(bytes);if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static bool Start()
    {
        var fields=Load();
        if(fields==null){using var form=Dialog(null);if(form.ShowDialog()!=DialogResult.OK)return false;fields=Load();}
        if(fields==null)return false;
        Signal=Normalize(fields[0]);secret=fields[1];Changed=false;
        Environment.SetEnvironmentVariable("SKYDIVE_ACCOUNT_ID",null);
        Environment.SetEnvironmentVariable("SKYDIVE_SIGNAL",Signal.AbsoluteUri);
        var target=ApplicationCore.Endpoint(Signal.AbsoluteUri);
        if(target.Official || target.Url!=Signal)throw new InvalidOperationException("该域名不是自建信令服务。");
        return true;
    }
    internal static void Configure(Form parent)
    {
        using var form=Dialog(Load()?[0]);
        if(form.ShowDialog(parent)==DialogResult.OK)
            MessageBox.Show(parent,"请先停止共享，退出浮窗后重新打开。新的连接设置将在下次启动时生效。","Windive · CPA");
    }
    internal static void Authorize(HttpRequestMessage request)
    {
        if(!Enabled)return;
        if(Changed || request.RequestUri!=Signal || secret==null)throw new InvalidOperationException("请退出并重新打开 Windive。");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);
        if(Binding!=null) request.Headers.Add("X-Windive-Session",Binding);
    }
    internal static void Pin(HttpResponseMessage response)
    {
        if(!Enabled||!response.IsSuccessStatusCode)return;
        if(!response.Headers.TryGetValues("X-Windive-Session",out var tokens) || tokens.SingleOrDefault() is not string id ||
           id.Length!=48 || !id.All(char.IsAsciiHexDigit) || (Binding!=null && id!=Binding))
            throw new InvalidOperationException("服务器未正确绑定本次会话。");
        Binding=id;
    }
    static async Task<string?> Check(Uri endpoint,string key)
    {
        using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
            {Timeout=TimeSpan.FromSeconds(14),MaxResponseContentBufferSize=8192};
        using var req=new HttpRequestMessage(HttpMethod.Post,endpoint.AbsoluteUri+"/check"){Content=new ByteArrayContent([])};
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        using var res=await http.SendAsync(req);
        if(!res.IsSuccessStatusCode)return (int)res.StatusCode switch {
            401=>"API Key 无效或已撤销，请检查后重试。",
            403=>"此 Key 未获 Skydive 授权，请联系管理员。",
            429=>"并发已满，请稍后重试。",
            503=>"暂无可用账号，或授权服务暂时不可用。",
            _=>"服务器未提供 Windive 接口，请检查域名。"};
        using var json=JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync());
        return json.RootElement.GetProperty("service").GetString()=="windive" && json.RootElement.GetProperty("authorized").GetBoolean()
          ? null : "服务验证失败，请检查域名。";
    }
    internal static Form Dialog(string? existing)
    {
        var ink=Color.FromArgb(23,32,52);var muted=Color.FromArgb(82,97,117);var blue=Color.FromArgb(33,89,194);
        var f=new Form{Text="Windive · CPA",Font=new Font("Microsoft YaHei UI",10),ForeColor=ink,BackColor=Color.White,
            StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
            AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,ClientSize=new Size(458,394),Icon=AppIcons.Window};
        Label Caption(string text,int y,int h,Color color,float size=10,FontStyle style=FontStyle.Regular){
            var label=new Label{Left=27,Top=y,Width=405,Height=h,Text=text,ForeColor=color,UseMnemonic=false,
                Font=new Font(f.Font.FontFamily,size,style)};f.Controls.Add(label);return label;
        }
        TextBox Field(string name,int y,string hint,bool hide){
            var box=new TextBox{Left=30,Top=y,Width=396,PlaceholderText=hint,UseSystemPasswordChar=hide,MaxLength=512,
                Font=new Font("Microsoft YaHei UI",11),AccessibleName=name,TabIndex=hide?1:0};f.Controls.Add(box);return box;
        }
        Caption("连接到 Skydive",23,40,ink,16,FontStyle.Bold);
        Caption("服务器将按你的 API Key 分配账号。",67,27,muted);
        Caption("服务器域名",108,25,ink,10,FontStyle.Bold);
        var host=Field("服务器域名",136,"例如 gateway.example.com",false);
        host.Text=existing==null ? "" : new Uri(existing).Authority;
        Caption("API Key",184,25,ink,10,FontStyle.Bold);
        var key=Field("API Key",212,existing==null?"输入你自己的 API Key":"重新输入 API Key 以更改连接",true);
        var note=Caption("仅连接可信的 HTTPS 服务器。密钥由当前 Windows 用户加密保存。",257,54,muted,9.5f);
        var ok=new Button{Text="验证并保存",Left=285,Top=326,Width=141,Height=41,FlatStyle=FlatStyle.Flat,
            BackColor=blue,ForeColor=Color.White,TabIndex=2,UseVisualStyleBackColor=false};ok.FlatAppearance.BorderSize=0;
        var clear=new Button{Text="清除连接",Left=29,Top=326,Width=112,Height=41,FlatStyle=FlatStyle.Flat,
            ForeColor=muted,Visible=existing!=null,TabIndex=3};clear.FlatAppearance.BorderColor=Color.FromArgb(217,225,235);
        void Problem(string message){note.ForeColor=Color.FromArgb(173,44,37);note.Text=message;}
        clear.Click+=(_,_)=>{
            if(MessageBox.Show(f,"删除本机保存的服务器和 API Key？","清除连接",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            try {File.Delete(StorePath);secret=null;Changed=true;f.DialogResult=DialogResult.OK;}
            catch {Problem("无法清除本机设置，请检查文件权限。");}
        };
        ok.Click+=async (_,_)=>{
            Uri uri;
            try {uri=Normalize(host.Text);}catch{Problem("请输入 HTTPS 域名，不要包含查询参数、账号或其他路径。");host.Focus();return;}
            var value=key.Text.Trim();if(!ValidKey(value)){Problem("请输入有效的 API Key，不能包含空格或换行。");key.Focus();return;}
            host.Enabled=key.Enabled=ok.Enabled=clear.Enabled=false;note.ForeColor=muted;note.Text="正在验证授权，不会共享屏幕或开启麦克风…";
            try {
                string? problem=await Check(uri,value);
                if(f.IsDisposed||!f.Visible)return;
                if(problem!=null){Problem(problem);return;}
                try {Save(uri,value);}catch{Problem("无法加密保存，请检查本机用户目录权限。");return;}
                secret=null;Changed=true;key.Clear();f.DialogResult=DialogResult.OK;
            }catch{if(!f.IsDisposed)Problem("无法验证服务，请检查网络、域名和 HTTPS 证书。");}
            finally{if(!f.IsDisposed)host.Enabled=key.Enabled=ok.Enabled=clear.Enabled=true;}
        };
        f.Controls.AddRange([clear,ok]);f.AcceptButton=ok;
        f.Shown+=(_,_)=>{if(existing==null)host.Focus();else key.Focus();};return f;
    }
}
