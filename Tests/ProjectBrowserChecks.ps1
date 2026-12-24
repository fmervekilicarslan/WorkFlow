[CmdletBinding()]
param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][Guid]$ProjectId, [Parameter(Mandatory)][Guid]$TaskId, [Parameter(Mandatory)][Guid]$OtherTaskId)
$ErrorActionPreference = 'Stop'
if ($BaseUrl -notmatch '^https://127\.0\.0\.1:\d+$' -or $env:WORKFLOW_BROWSER_CERT_SPKI -notmatch '^[A-Za-z0-9+/]{43}=$' -or [string]::IsNullOrWhiteSpace($env:WORKFLOW_BROWSER_COOKIE)) { throw 'A pinned isolated HTTPS server and real authenticated test cookie are required.' }
$chromePath = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
if (-not (Test-Path -LiteralPath $chromePath)) { throw 'Chrome is required for optional browser checks.' }
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $debugPort = $probe.LocalEndpoint.Port; $probe.Stop()
$profile = Join-Path ([IO.Path]::GetTempPath()) ('workflow-projects-' + [Guid]::NewGuid().ToString('N'))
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
    $r = Cdp 'Runtime.evaluate' @{expression=$expression;returnByValue=$true;awaitPromise=$true}
    if ($r.exceptionDetails) { throw ('Browser evaluation failed: ' + $r.exceptionDetails.text + ' ' + $r.exceptionDetails.exception.description) }
    return $r.result.value
}
function OpenPage($path) {
    Cdp 'Page.navigate' @{url=($BaseUrl + $path)} | Out-Null
    Start-Sleep -Milliseconds 150
    Eval 'new Promise(resolve=>{function wait(){if(document.readyState==="complete"&&document.querySelector("main"))document.fonts.ready.then(()=>resolve(true));else setTimeout(wait,30)}wait()})' | Out-Null
    Eval ('window.qaTaskId="' + $TaskId + '";window.qaCard=()=>document.querySelector(`[data-board-card][data-task-id="${window.qaTaskId}"]`);') | Out-Null
}
function ClickView($view) {
    Eval ('document.querySelector("[data-task-view=' + $view + ']").click()') | Out-Null
    Start-Sleep -Milliseconds 250
    Eval 'new Promise(resolve=>{function wait(){if(document.readyState==="complete"&&document.querySelector("main"))resolve(true);else setTimeout(wait,30)}wait()})' | Out-Null
    Eval ('window.qaTaskId="' + $TaskId + '";window.qaCard=()=>document.querySelector(`[data-board-card][data-task-id="${window.qaTaskId}"]`);') | Out-Null
}
function Check($ok, $label) {
    if (-not $ok) { throw ('FAIL: ' + $label) }
    $script:passed++; Write-Output ('PASS: Browser ' + $label)
}
function WaitPage($path) {
    Eval ('new Promise(resolve=>{function wait(){if(location.pathname===' + (ConvertTo-Json $path -Compress) + '&&document.readyState==="complete"&&document.querySelector("main"))document.fonts.ready.then(()=>resolve(true));else setTimeout(wait,30)}wait()})') | Out-Null
}
function SaveScreenshot($name) {
    $capture = Cdp 'Page.captureScreenshot' @{format='png';captureBeyondViewport=$false}
    $destination = Join-Path (Get-Location) ('.local-checkpoints/project-polish-' + $name + '.png')
    [IO.File]::WriteAllBytes($destination, [Convert]::FromBase64String($capture.data))
}
try {
    for($i=0;$i -lt 30;$i++) {
        try { $targets=Invoke-RestMethod "http://127.0.0.1:$debugPort/json/list" -TimeoutSec 1; break } catch { Start-Sleep -Milliseconds 100 }
    }
    $page=$targets | Where-Object type -eq 'page' | Select-Object -First 1
    $socket.ConnectAsync([Uri]$page.webSocketDebuggerUrl,[Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
    Cdp 'Page.enable' @{} | Out-Null
    Cdp 'Network.enable' @{} | Out-Null
    $cookieResult = Cdp 'Network.setCookie' @{name='.WorkFlow.Identity';value=$env:WORKFLOW_BROWSER_COOKIE;url=$BaseUrl;secure=$true;httpOnly=$true;sameSite='Lax'}
    if (-not $cookieResult.success) { throw 'Authenticated HTTPS browser cookie was rejected.' }
    foreach($width in @(1440,768,390,320)) {
        Cdp 'Emulation.setDeviceMetricsOverride' @{width=$width;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
        foreach($theme in @('light','dark')) {
            OpenPage ('/Tasks?view=list&projectId=' + $ProjectId)
            Eval ('document.querySelector(`[data-theme-choice="' + $theme + '"]`).click()') | Out-Null
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth') "scoped task list fits $width px $theme"
            Check (Eval ('!!document.querySelector(`[data-list-task="' + $TaskId + '"]`)&&!document.querySelector(`[data-list-task="' + $OtherTaskId + '"]`)')) "task list excludes another project at $width px $theme"
            Check (Eval 'document.querySelector("[data-project-tab=list]").getAttribute("aria-current")==="page"') "list project tab is selected at $width px $theme"
            Check (Eval ('[...document.querySelectorAll("[data-task-view]")].every(a=>new URL(a.href).searchParams.get("projectId")==="' + $ProjectId + '")')) "list and board links preserve selected project at $width px $theme"
            Eval 'document.querySelector("[data-task-view=board]").click()' | Out-Null
            Start-Sleep -Milliseconds 250
            Check (Eval ('new URL(location.href).searchParams.get("projectId")==="' + $ProjectId + '"&&!!document.querySelector(`[data-board-card][data-task-id="' + $TaskId + '"]`)&&!document.querySelector(`[data-board-card][data-task-id="' + $OtherTaskId + '"]`)')) "board navigation retains project scope at $width px $theme"
            Check (Eval 'document.querySelector("[data-project-tab=board]").getAttribute("aria-current")==="page"') "board project tab is selected at $width px $theme"
            OpenPage ('/Calendar?view=month&date=2028-02-29&projectId=' + $ProjectId)
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth') "scoped calendar contains page overflow at $width px $theme"
            Check (Eval ('document.querySelectorAll("[data-calendar-choice]").length===3&&[...document.querySelectorAll("[data-calendar-choice]")].every(a=>new URL(a.href).searchParams.get("projectId")==="' + $ProjectId + '")')) "calendar view links preserve project at $width px $theme"
            Check (Eval 'document.querySelector("[data-project-tab=calendar]").getAttribute("aria-current")==="page"') "calendar project tab is selected at $width px $theme"
            OpenPage ('/Projects/Details/' + $ProjectId)
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth&&!!document.querySelector("main h1")') "project details fits $width px $theme"
            Check (Eval ('document.querySelectorAll("[data-project-tabs] [data-project-tab]").length===6&&document.querySelector("[data-project-tab=overview]").getAttribute("aria-current")==="page"&&[...document.querySelectorAll("[data-project-tabs] [data-project-tab]")].filter(a=>!["overview","members","reports"].includes(a.dataset.projectTab)).every(a=>new URL(a.href).searchParams.get("projectId")==="' + $ProjectId + '")&&document.querySelector("[data-project-tab=reports]").href.endsWith("/' + $ProjectId + '")&&!!document.querySelector("[data-project-tab=members]")')) "project tabs expose scoped views, reports and member management at $width px $theme"
            Check (Eval '!!document.querySelector("progress")&&getComputedStyle(document.querySelector("progress")).height!=="0px"') "project progress remains visible at $width px $theme"
            Check (Eval ('[...document.querySelectorAll("main a[href]")].filter(a=>["/Tasks","/Calendar"].includes(new URL(a.href).pathname)).every(a=>new URL(a.href).searchParams.get("projectId")==="' + $ProjectId + '")')) "project detail task links retain scope at $width px $theme"
            OpenPage ('/ProjectReports/Index/' + $ProjectId)
            if (-not (Eval 'document.documentElement.scrollWidth<=innerWidth')) {
                Write-Output ('DIAGNOSTIC: Report overflow ' + (Eval 'JSON.stringify({width:innerWidth,scroll:document.documentElement.scrollWidth,elements:[...document.querySelectorAll("main *")].filter(e=>e.getBoundingClientRect().right>innerWidth+1).slice(0,8).map(e=>({tag:e.tagName,cls:e.className,width:e.getBoundingClientRect().width}))})'))
            }
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth&&!!document.querySelector("progress")&&document.querySelector("[data-project-tab=reports]").getAttribute("aria-current")==="page"') "project report fits and selects its tab at $width px $theme"
            OpenPage ('/Subtasks?taskId=' + $TaskId)
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth&&!!document.querySelector("input[name=title]")') "subtask editor fits at $width px $theme"
            OpenPage '/Projects'
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth&&!!document.querySelector("main h1")') "projects overview fits $width px $theme"
            OpenPage '/Projects/Create'
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth&&!!document.querySelector("input[name=Name]")&&!!document.querySelector("input[name=Code]")&&!!document.querySelector("input[name=Color]")') "project form remains usable at $width px $theme"
            if ($width -eq 1440) {
                Check (Eval 'scrollY===0&&[document.querySelector(".pen-project-palette"),document.querySelector("[data-project-preview]")].every(element=>{if(!element)return false;const bounds=element.getBoundingClientRect();return bounds.width>0&&bounds.height>0&&bounds.top>=0&&bounds.bottom<=innerHeight})') "entire palette and live preview fit together without scrolling at 1440x900 $theme"
            }
            Check (Eval 'document.querySelectorAll("[data-color-option]").length>=6&&document.querySelectorAll("input[name=Icon][type=radio]").length>=12&&![...document.querySelectorAll("input[name=Icon][type=radio]")].some(r=>!r.closest("label").querySelector("svg use")||!r.closest("label").title)&&!document.querySelector("input[type=color],select[name=Icon]")') "palette and expanded icon choices expose explanatory tooltips at $width px $theme"
            Check (Eval '(()=>{const swatch=document.querySelector("[data-color-option]");swatch.click();return document.querySelector("input[name=Color]").value.toUpperCase()===swatch.dataset.colorOption.toUpperCase()})()') "palette selection updates submitted color at $width px $theme"
            Check (Eval '(()=>{const color=document.querySelector("[data-custom-color]");color.value="#123ABC";color.dispatchEvent(new Event("input",{bubbles:true}));const icon=document.querySelector("input[name=Icon][value=book]");icon.click();const preview=document.querySelector("[data-project-preview]");return preview&&preview.querySelector("use").getAttribute("href").endsWith("book")&&getComputedStyle(preview).getPropertyValue("--project-color").trim().toUpperCase()==="#123ABC"})()') "custom color and icon update the live preview at $width px $theme"
            if ($width -eq 1440 -and $theme -eq 'light') { SaveScreenshot 'form-desktop-light' }
            if ($width -eq 320 -and $theme -eq 'dark') { SaveScreenshot 'form-mobile-dark' }
        }
    }
    OpenPage ('/Projects/Edit/' + $ProjectId)
    Check (Eval '!!document.querySelector("input[name=Icon]:checked")&&!!document.querySelector("[data-project-preview] svg use")') 'edit form loads its persisted visual selection'
    Eval 'window.qaOriginalIcon=document.querySelector("input[name=Icon]:checked").value;document.querySelector("input[name=Icon]:checked").focus()' | Out-Null
    Cdp 'Input.dispatchKeyEvent' @{type='keyDown';key='ArrowRight';code='ArrowRight';windowsVirtualKeyCode=39} | Out-Null
    Cdp 'Input.dispatchKeyEvent' @{type='keyUp';key='ArrowRight';code='ArrowRight';windowsVirtualKeyCode=39} | Out-Null
    Check (Eval 'document.activeElement.name==="Icon"&&document.querySelector("input[name=Icon]:checked").value!==window.qaOriginalIcon') 'native icon radios support real arrow-key selection'
    Eval 'document.querySelector("[data-custom-color]").value="#18A57B";document.querySelector("[data-custom-color]").dispatchEvent(new Event("input",{bubbles:true}));document.querySelector("input[name=Icon][value=book]").click();document.querySelector("[data-project-form]").requestSubmit()' | Out-Null
    Start-Sleep -Milliseconds 200
    WaitPage ('/Projects/Details/' + $ProjectId)
    OpenPage ('/Projects/Edit/' + $ProjectId)
    Check (Eval 'document.querySelector("input[name=Color]").value.toUpperCase()==="#18A57B"&&document.querySelector("input[name=Icon]:checked").value==="book"') 'visual edit selection persists after a normal browser form submission'
    OpenPage '/Projects/Create'
    $browserCode = 'Q' + [Guid]::NewGuid().ToString('N').Substring(0,12).ToUpperInvariant()
    Eval ('document.querySelector("input[name=Name]").value="Browser visual project";document.querySelector("input[name=Code]").value="' + $browserCode + '";document.querySelector("[data-color-option]").click();document.querySelector("input[name=Icon][value=rocket]").click();document.querySelector("[data-project-form]").requestSubmit()') | Out-Null
    Start-Sleep -Milliseconds 250
    Eval 'new Promise(resolve=>{function wait(){if(location.pathname.startsWith("/Projects/Details/")&&document.readyState==="complete")resolve(true);else setTimeout(wait,30)}wait()})' | Out-Null
    $browserProjectId = Eval 'location.pathname.split("/").pop()'
    Check ($browserProjectId -match '^[a-f0-9-]{36}$') 'visual create submits a project through the normal browser form'
    OpenPage ('/Projects/Edit/' + $browserProjectId)
    Check (Eval 'document.querySelector("input[name=Icon]:checked").value==="rocket"&&document.querySelector("input[name=Color]").value.startsWith("#")') 'created project reloads its selected color and icon'
    OpenPage ('/Projects/Details/' + $browserProjectId)
    Eval 'document.querySelector("form[action*=Archive]").requestSubmit()' | Out-Null
    Start-Sleep -Milliseconds 250
    WaitPage ('/Projects/Details/' + $browserProjectId)
    Check (Eval ('!document.querySelector(`[data-project-active] [data-project-id="' + $browserProjectId + '"]`)&&!!document.querySelector(`[data-project-archived] [data-project-id="' + $browserProjectId + '"]`)')) 'archived project is separated from active sidebar projects'
    Check (Eval 'document.querySelectorAll("[data-project-tabs] [data-project-tab]").length===6&&!!document.querySelector("form[action*=Restore]")') 'archived overview retains readable project tabs and restore control'
    OpenPage ('/Projects/Details/' + $ProjectId)
    Cdp 'Emulation.setDeviceMetricsOverride' @{width=1440;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
    Check (Eval ('(()=>{const item=document.querySelector(`[data-project-active] [data-project-id="' + $ProjectId + '"]`);return item&&item.querySelector("svg use")&&item.getAttribute("aria-current")==="page"&&item.textContent.trim().length>0})()')) 'active sidebar project has an icon, label and current-page state'
    SaveScreenshot 'overview-desktop'
    Cdp 'Emulation.setScriptExecutionDisabled' @{value=$true} | Out-Null
    OpenPage ('/Projects/Edit/' + $ProjectId)
    Check (Eval 'document.querySelector("input[name=Color]").type==="text"&&document.querySelectorAll("input[name=Icon][type=radio]").length>=12') 'color text and expanded visual icon controls remain usable without JavaScript'
    Eval 'document.querySelector("input[name=Color]").value="#2468AC";document.querySelector("input[name=Icon][value=star]").checked=true;document.querySelector("[data-project-form]").requestSubmit()' | Out-Null
    Start-Sleep -Milliseconds 250
    WaitPage ('/Projects/Details/' + $ProjectId)
    Cdp 'Emulation.setScriptExecutionDisabled' @{value=$false} | Out-Null
    OpenPage ('/Projects/Edit/' + $ProjectId)
    Check (Eval 'document.querySelector("input[name=Color]").value.toUpperCase()==="#2468AC"&&document.querySelector("input[name=Icon]:checked").value==="star"') 'normal form submission persists custom color and icon without JavaScript'
    Write-Output "$script:passed project browser checks passed. Real Chrome DOM and navigation; viewport emulation."
} finally {
    $socket.Dispose()
    if (-not $chrome.HasExited) { Stop-Process -Id $chrome.Id -ErrorAction SilentlyContinue }
}
