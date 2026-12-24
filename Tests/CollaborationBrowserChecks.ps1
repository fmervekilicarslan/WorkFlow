[CmdletBinding()]
param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][Guid]$ProjectId,
    [Parameter(Mandatory)][Guid]$TaskId, [Parameter(Mandatory)][string]$CurrentUserId)
$ErrorActionPreference = 'Stop'
if ($BaseUrl -notmatch '^https://127\.0\.0\.1:\d+$' -or $env:WORKFLOW_BROWSER_CERT_SPKI -notmatch '^[A-Za-z0-9+/]{43}=$' -or [string]::IsNullOrWhiteSpace($env:WORKFLOW_BROWSER_COOKIE)) { throw 'A pinned isolated HTTPS server and authenticated cookie are required.' }
if ($CurrentUserId -notmatch '^[a-f0-9]{32}$') { throw 'An owned QA account identity is required.' }
$chromePath = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
if (-not (Test-Path -LiteralPath $chromePath)) { throw 'Chrome is required for optional collaboration browser checks.' }
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $debugPort = $probe.LocalEndpoint.Port; $probe.Stop()
$profile = Join-Path ([IO.Path]::GetTempPath()) ('workflow-collaboration-' + [Guid]::NewGuid().ToString('N'))
$chrome = Start-Process $chromePath -WindowStyle Hidden -PassThru -ArgumentList @('--headless=new', "--ignore-certificate-errors-spki-list=$env:WORKFLOW_BROWSER_CERT_SPKI", '--remote-debugging-address=127.0.0.1', "--remote-debugging-port=$debugPort", "--user-data-dir=$profile", '--no-first-run', '--no-default-browser-check', 'about:blank')
$socket = [Net.WebSockets.ClientWebSocket]::new()
$script:messageId = 0
$script:passed = 0
function Cdp($method, $parameters) {
    $timeout = [Threading.CancellationTokenSource]::new(15000)
    $script:messageId++; $id = $script:messageId
    $bytes = [Text.Encoding]::UTF8.GetBytes((@{id=$id;method=$method;params=$parameters} | ConvertTo-Json -Depth 30 -Compress))
    $socket.SendAsync([ArraySegment[byte]]::new($bytes),[Net.WebSockets.WebSocketMessageType]::Text,$true,$timeout.Token).GetAwaiter().GetResult() | Out-Null
    do {
        $stream = [IO.MemoryStream]::new()
        do { $buffer=New-Object byte[] 65536; $received=$socket.ReceiveAsync([ArraySegment[byte]]::new($buffer),$timeout.Token).GetAwaiter().GetResult();$stream.Write($buffer,0,$received.Count) } while(-not $received.EndOfMessage)
        $reply = [Text.Encoding]::UTF8.GetString($stream.ToArray()) | ConvertFrom-Json
        $stream.Dispose()
    } while($reply.id -ne $id)
    $timeout.Dispose()
    if ($reply.error) { throw ('CDP failed: ' + $method) }
    return $reply.result
}
function Eval($expression) {
    $result = Cdp 'Runtime.evaluate' @{expression=$expression;returnByValue=$true;awaitPromise=$true}
    if ($result.exceptionDetails) { throw ('Browser evaluation failed: ' + $result.exceptionDetails.text) }
    return $result.result.value
}
function OpenPage($path) {
    Cdp 'Page.navigate' @{url=($BaseUrl + $path)} | Out-Null
    Start-Sleep -Milliseconds 150
    Eval 'new Promise(resolve=>{function wait(){if(document.readyState==="complete"&&document.querySelector("main"))document.fonts.ready.then(()=>resolve(true));else setTimeout(wait,30)}wait()})' | Out-Null
}
function Check($ok, $label) {
    if (-not $ok) { throw ('FAIL: ' + $label) }
    $script:passed++; Write-Output ('PASS: Collaboration browser ' + $label)
}
try {
    for ($i=0;$i -lt 30;$i++) {
        try { $targets=Invoke-RestMethod "http://127.0.0.1:$debugPort/json/list" -TimeoutSec 1; break } catch { Start-Sleep -Milliseconds 100 }
    }
    $page=$targets | Where-Object type -eq 'page' | Select-Object -First 1
    $socket.ConnectAsync([Uri]$page.webSocketDebuggerUrl,[Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
    Cdp 'Page.enable' @{} | Out-Null
    Cdp 'Network.enable' @{} | Out-Null
    $cookie = Cdp 'Network.setCookie' @{name='.WorkFlow.Identity';value=$env:WORKFLOW_BROWSER_COOKIE;url=$BaseUrl;secure=$true;httpOnly=$true;sameSite='Lax'}
    if (-not $cookie.success) { throw 'Authenticated browser cookie was rejected.' }
    foreach ($width in @(1440,768,390,320)) {
        foreach ($theme in @('light','dark')) {
            Cdp 'Emulation.setDeviceMetricsOverride' @{width=$width;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
            OpenPage ('/Projects/Members/' + $ProjectId)
            Eval ('localStorage.setItem("workflow-theme","' + $theme + '");document.documentElement.dataset.theme="' + $theme + '"') | Out-Null
            Check (Eval '!!document.querySelector("[data-project-members]")&&document.querySelectorAll("[data-member-row]").length===4') "accepted members appear at $width px $theme"
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1') "member management fits viewport at $width px $theme"
            Check (Eval '!!document.querySelector("form[action*=Invite] input[name=email]")&&!!document.querySelector("form[action*=Invite] input[name=__RequestVerificationToken]")') "invitation form uses a protected normal submission at $width px $theme"
            OpenPage ('/Tasks/Edit/' + $TaskId)
            Check (Eval '!!document.querySelector("[data-assignee-picker]")&&!!document.querySelector("[data-assignee-search]")&&document.querySelectorAll("[data-assignee-select] option").length===5') "picker contains only accepted project members and unassigned at $width px $theme"
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1') "task assignment fits viewport at $width px $theme"
            Eval 'document.querySelector("[data-clear-assignee]").click()' | Out-Null
            Check (Eval 'document.querySelector("[data-assignee-select]").value===""') "clear responsibility updates submitted value at $width px $theme"
            Eval 'document.querySelector("[data-assign-self]").click()' | Out-Null
            Check (Eval ('document.querySelector("[data-assignee-select]").value==="' + $CurrentUserId + '"')) "assign to self selects current accepted member at $width px $theme"
            Eval 'document.querySelector("[data-assignee-search]").value="no-member-matches-this";document.querySelector("[data-assignee-search]").dispatchEvent(new Event("input",{bubbles:true}))' | Out-Null
            Check (Eval '[...document.querySelectorAll("[data-assignee-select] option")].filter(option=>option.value&&!option.hidden).length===0') "member search excludes unmatched choices at $width px $theme"
            OpenPage '/Tasks/MyTasks?scope=all'
            Check (Eval 'document.querySelectorAll("[data-my-tasks-tabs] a").length===3&&[...document.querySelectorAll("[data-my-tasks-tabs] a")].filter(a=>a.getAttribute("aria-current")==="page").length===1') "MyTasks exposes three accessible scopes at $width px $theme"
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1') "MyTasks fits viewport at $width px $theme"
            OpenPage '/Invitations'
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1&&!!document.querySelector("main")') "in-app invitations fit viewport at $width px $theme"
        }
    }
    OpenPage ('/Tasks/Edit/' + $TaskId)
    Cdp 'Emulation.setScriptExecutionDisabled' @{value=$true} | Out-Null
    OpenPage ('/Tasks/Edit/' + $TaskId)
    Check (Eval 'document.querySelector("[data-assignee-select]").name==="AssigneeId"&&!document.querySelector("[data-assignee-select]").disabled') 'assignment select remains available without JavaScript'
    Cdp 'Emulation.setScriptExecutionDisabled' @{value=$false} | Out-Null
    $roleCookies = @{
        Owner = $env:WORKFLOW_BROWSER_COOKIE
        Admin = $env:WORKFLOW_BROWSER_ADMIN_COOKIE
        Member = $env:WORKFLOW_BROWSER_MEMBER_COOKIE
        Viewer = $env:WORKFLOW_BROWSER_VIEWER_COOKIE
    }
    foreach ($role in @('Owner','Admin','Member','Viewer')) {
        if ([string]::IsNullOrWhiteSpace($roleCookies[$role])) { throw 'Four real role sessions are required.' }
        $result = Cdp 'Network.setCookie' @{name='.WorkFlow.Identity';value=$roleCookies[$role];url=$BaseUrl;secure=$true;httpOnly=$true;sameSite='Lax'}
        if (-not $result.success) { throw 'Role session rejected.' }
        foreach ($width in @(1440,390)) {
            Cdp 'Emulation.setDeviceMetricsOverride' @{width=$width;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
            OpenPage ('/Tasks/Details/' + $TaskId)
            if ($role -eq 'Viewer') {
                Check (Eval '!document.querySelector(".pen-workspace-menu")&&!document.querySelector("[data-workspace-field]")') "$role has no empty detail menu at $width px"
            } else {
                Check (Eval '(()=>{const menu=document.querySelector(".pen-workspace-menu");if(!menu)return false;menu.querySelector("summary").click();return menu.open&&!!menu.querySelector("a[href*=Edit]")&&!!menu.querySelector("form[action*=Delete] button")})()') "$role opens a populated task menu at $width px"
                Eval 'document.querySelector(".pen-workspace-menu a[href*=Edit]").click()' | Out-Null
                Start-Sleep -Milliseconds 250
                Check (Eval 'location.pathname.includes("/Tasks/Edit/")&&!!document.querySelector("form input[name=Title]")') "$role task menu edit link works at $width px"
            }
            OpenPage ('/Tasks?view=list&projectId=' + $ProjectId)
            if ($role -eq 'Viewer') {
                Check (Eval '[...document.querySelectorAll(".pen-row-actions")].every(cell=>cell.textContent.trim().length>0&&!cell.querySelector("a[href*=Edit],form[action*=Delete]"))') "$role receives readable operation cells at $width px"
            } else {
                Check (Eval '[...document.querySelectorAll(".pen-row-actions")].length>0&&[...document.querySelectorAll(".pen-row-actions")].every(cell=>!!cell.querySelector("a[href*=Edit]")&&!!cell.querySelector("form[action*=Delete] button"))') "$role has usable list operations at $width px"
            }
        }
    }
    Write-Output "$script:passed collaboration browser checks passed. Real Chrome DOM, normal form semantics and viewport emulation."
} finally {
    $socket.Dispose()
    if (-not $chrome.HasExited) { Stop-Process -Id $chrome.Id -ErrorAction SilentlyContinue }
}
