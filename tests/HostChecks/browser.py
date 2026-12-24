"""Run only against a disposable Chromium profile with an in-memory test page."""
from pathlib import Path
import argparse
import subprocess
import locale
import ctypes
from playwright.sync_api import sync_playwright

parser = argparse.ArgumentParser()
parser.add_argument('--configuration', default='Debug')
parser.add_argument('--channel', default='chrome')
parser.add_argument('--commit', action='store_true')
parser.add_argument('--suffix', action='store_true')
parser.add_argument('--inline', action='store_true')
parser.add_argument('--candidate-key', action='store_true', help='accept the inline candidate with the registered Alt+1')
parser.add_argument('--paragraph', action='store_true', help='click an inline candidate in a blank rich-text paragraph')
parser.add_argument('--lines', action='store_true', help='probe multi-line eligibility without clipboard access')
parser.add_argument('--field')
parser.add_argument('--group', action='store_true', help='contenteditable without a textbox role')
parser.add_argument('--pinyin', action='store_true', help='exercise the active Chinese IME in the offline editor')
parser.add_argument('--workflow', action='store_true')
parser.add_argument('--action', choices=['dictate','edit','translate'], help='exercise one workflow in the selected field')
parser.add_argument('--collapsed', action='store_true', help='diagnose HTML whitespace normalization')
args = parser.parse_args()
host = Path(__file__).parent / 'bin' / args.configuration / 'net10.0-windows' / 'InputAssistant.HostChecks.dll'
def activate_host():
    user32=ctypes.WinDLL('user32')
    title=ctypes.create_unicode_buffer(200)
    own=[]
    @ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def collect(hwnd,_):
        if user32.IsWindowVisible(hwnd):
            user32.GetWindowTextW(hwnd,title,len(title))
            if 'InputAssistant 临时测试' in title.value: own.append(hwnd)
        return True
    user32.EnumWindows(collect,0)
    print('Identified controlled host',len(own),'Foreground',user32.GetForegroundWindow() in own,flush=True)
    if len(own)==1 and user32.GetForegroundWindow()!=own[0]:
        print('Activate controlled test',user32.SetForegroundWindow(own[0]),flush=True)

with sync_playwright() as pw:
    browser = pw.chromium.launch(channel=args.channel, headless=False,
        args=['--force-renderer-accessibility', '--window-size=680,450', '--disable-background-networking'])
    try:
        page = browser.new_page(viewport={'width': 660, 'height': 380}, offline=True)
        page.set_content('''<meta charset="UTF-8"><title>InputAssistant 临时测试</title>
        <h2>输入框定位测试</h2>
        <input id="first" value="蓝图和蓝图"><input id="second" value="蓝图和蓝图">
        <textarea>蓝图和蓝图</textarea><span id="status">准备中</span>
        <div contenteditable="true" role="textbox">蓝图和蓝图</div><span id="count">0</span>''')
        page.wait_for_function("()=>document.readyState==='complete' && document.fonts.status==='loaded'")
        page.bring_to_front()
        print('Host', args.channel, browser.version)
        if args.group:
            page.locator('[contenteditable]').evaluate("e=>e.removeAttribute('role')")
        if args.pinyin and not args.inline:
            item=page.locator('[contenteditable]')
            item.evaluate('''e=>{
                e.id='ime-fixture';
                e.innerHTML='<p><br></p>';
                window.commits=0; window.sent=0;
                e.onkeydown=k=>{if(k.key==='Enter') sent++};
                e.addEventListener('compositionend',()=>commits++);
            }''')
            with subprocess.Popen(['dotnet',str(host),'--workflow','--tray','--web','--pinyin'],
                    stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
                    creationflags=subprocess.CREATE_NO_WINDOW) as probe:
                assert probe.stdout.readline().strip()==b'READY'
                activate_host()
                item.click()
                out,err=probe.communicate(b'start\n',timeout=25)
                if probe.returncode:
                    raise RuntimeError((out+err).decode(locale.getencoding(),'replace'))
                assert item.evaluate("e=>commits>=3 && sent===0 && e===document.activeElement && /^.[，,].$/u.test(e.textContent)")
                print('Pinyin commit, punctuation, commit, Esc, picker and focus passed. Enter 0.')
            raise SystemExit(0)
        if args.inline:
            paragraph = args.paragraph or args.pinyin
            controls = ['[contenteditable]'] if paragraph else ['textarea','[contenteditable]','#first']
            for control in controls:
                if args.field and args.field!=control: continue
                cmd=['dotnet', str(host), '--workflow', '--tray', '--web', '--inline']
                if args.candidate_key:
                    cmd.append('--candidate-key')
                if args.pinyin:
                    cmd.append('--pinyin')
                if paragraph:
                    cmd.append('--paragraph')
                if args.lines:
                    cmd.append('--lines')
                    if control=='#first': cmd.append('--single')
                with subprocess.Popen(cmd,
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                        creationflags=subprocess.CREATE_NO_WINDOW) as probe:
                    assert probe.stdout.readline().strip()==b'READY'
                    item=page.locator(control)
                    if paragraph:
                        item.evaluate("e=>{e.innerHTML='<p><br></p>';e.style.whiteSpace='pre-wrap'}")
                    if args.pinyin:
                        item.evaluate("""e=>{
                            e.id='ime-fixture';window.commits=[];
                            e.addEventListener('compositionend',event=>commits.push(event.data));
                        }""")
                    item.click()
                    item.evaluate('''e=>{
                        if (e.setSelectionRange) e.setSelectionRange(e.value.length,e.value.length);
                        else if(e.firstChild.nodeName==='P') getSelection().collapse(e.firstChild,0);
                        else getSelection().setBaseAndExtent(e.firstChild,5,e.firstChild,5);
                        window.states=[];window.sent=0;window.left=0;
                        e.oninput=()=>states.push(e.value??e.textContent);
                        e.onkeydown=k=>{
                            if(k.key==='Enter') sent++;
                            if(states.at(-1)==='通过' && k.shiftKey && k.key==='ArrowLeft') left++;
                        };
                    }''')
                    activate_host()
                    probe.stdin.write(b'start\n')
                    probe.stdin.flush()
                    if not args.pinyin and probe.stdout.readline().strip()==b'TYPE':
                        page.keyboard.insert_text("通过")
                    out,err=probe.communicate(timeout=18)
                    print(control, out.decode(locale.getencoding(),'replace'),err.decode(locale.getencoding(),'replace'), flush=True)
                    if probe.returncode:
                        raise RuntimeError("Controlled name selection failed")
                    states,sent=page.evaluate('[states,sent]')
                    print("Observed",states,"Enter",sent)
                    if args.pinyin:
                        commits=page.evaluate('commits')
                        assert "通过" in commits, commits
                    prefix="" if paragraph else "蓝图和蓝图"
                    if args.lines:
                        assert states==[prefix+"通过"] and sent==0
                        assert item.evaluate('e=>e.selectionStart===7 && e.selectionEnd===7 ||'
                                             'e.isContentEditable && getSelection().isCollapsed && getSelection().anchorOffset===e.textContent.length')
                    else:
                        assert states.count(prefix+"已审阅，同意。")==1 and states[-1]==prefix+"通过" and sent==0
                        if paragraph:
                            assert item.evaluate('e=>e===document.activeElement && left===2 && getSelection().isCollapsed')
            raise SystemExit(0)
        if args.workflow:
            scenarios = [('textarea', False), ('[contenteditable]', True)]
            if args.action:
                scenarios = [(c, args.action=='dictate') for c in ['#first','textarea','[contenteditable]']]
            for control, voice in scenarios:
                if args.field and args.field != control:
                    continue
                cmd = ['dotnet',str(host),'--workflow','--tray','--web']+(['--voice'] if voice else [])
                if args.action == 'translate':
                    cmd.append('--translation')
                probe = subprocess.Popen(cmd,stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                         creationflags=subprocess.CREATE_NO_WINDOW)
                if probe.stdout.readline().strip() != b'READY':
                    raise RuntimeError("Test host failed to initialize")
                item = page.locator(control)
                if voice and not args.collapsed:
                    item.evaluate("e=>e.style.whiteSpace='pre-wrap'")
                scope = "项目暂定周二交付 v2.1。"
                before = "聊天草稿 " if voice else "前文 " + scope + " 尾段"
                after = before + "这是一张城市发展的蓝图。" if voice else before.replace('周二', '周四')
                if args.action == 'translate':
                    after = before.replace(scope, "Delivery of v2.1 is tentatively scheduled for Tuesday.")
                siblings = """e=>Array.from(document.querySelectorAll('input,textarea,[contenteditable]'))
                    .filter(x=>x!==e).map(x=>x.value??x.textContent)"""
                untouched=item.evaluate(siblings)
                page.bring_to_front()
                item.click()
                item.evaluate('''(e, [before, voice]) => {
                    const left=voice ? before.length : 3, right=voice ? before.length : before.length-3;
                    if(e.setSelectionRange) { e.value=before; e.setSelectionRange(left,right); }
                    else {
                        e.textContent=before;
                        getSelection().setBaseAndExtent(e.firstChild,left,e.firstChild,right);
                    }
                    window.samples=[];
                    window.sent=0;
                    e.onkeydown=event=>{if(event.key==='Enter') window.sent++};
                    e.oninput=()=>samples.push(e.value??e.textContent)
                }''', [before,voice])
                activate_host()
                page.wait_for_function("()=>document.hasFocus()", timeout=2500)
                out,err=probe.communicate(b"start\n", timeout=25)
                print(control, out.decode(locale.getencoding(),'replace'),err.decode(locale.getencoding(),'replace'), flush=True)
                if probe.returncode:
                    raise RuntimeError("Controlled flow failed")
                states, sent = page.evaluate("[samples,sent]")
                print("Fully applied",states.count(after),"Restored",states[-1]==before,"Enter",sent,flush=True)
                if not(states.count(after)==1 and states[-1]==before):
                    print("Controlled DOM",repr(before), repr(after),repr(states[-3:]), flush=True)
                    if voice and args.collapsed and states[-1]==before.rstrip() and sent==0:
                        print("LIMITATION: HTML white-space:normal collapses an invisible trailing space.")
                        continue
                assert states.count(after)==1 and states[-1]==before and sent==0
                assert item.evaluate(siblings)==untouched
            raise SystemExit(0)
        for field in ['#first', '#second', 'textarea', '[contenteditable]']:
            if args.field and args.field!=field:
                continue
            item = page.locator(field)
            item.click()
            item.evaluate('''e => {
              e.focus();
              if (e.setSelectionRange) e.setSelectionRange(3,5);
              else getSelection().setBaseAndExtent(e.firstChild,3,e.firstChild,5);
            }''')
            if args.suffix:
                item.evaluate("e=>e.setSelectionRange?e.setSelectionRange(5,5):getSelection().collapseToEnd()")
            print('Control', field, item.evaluate("e=>[document.hasFocus(),e===document.activeElement,e.selectionStart,e.selectionEnd]"), flush=True)
            item.evaluate("e => { window.samples=[];e.oninput=()=>samples.push(e.value??e.textContent) }")
            page.wait_for_function("suffix=>document.hasFocus() && getSelection().toString()===(suffix?'':'蓝图')", arg=args.suffix, timeout=2500)
            activate_host()
            command = ['dotnet', str(host), 'probe']
            if args.suffix:
                command.append('suffix')
                if field=='[contenteditable]':
                    with subprocess.Popen(command+['moved'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                            creationflags=subprocess.CREATE_NO_WINDOW) as moving:
                        assert moving.stdout.readline().strip()==b'MOVE'
                        item.evaluate("e=>getSelection().collapse(e.firstChild,2)")
                        out,_=moving.communicate(b'moved\n',timeout=8)
                        print(out.decode(locale.getencoding(),'replace'))
                        assert moving.returncode==0 and page.evaluate(
                            "document.hasFocus() && getSelection().isCollapsed && getSelection().anchorOffset===2 && !samples.length")
                    item.evaluate("e=>getSelection().collapse(e.firstChild,5)")
            if args.commit:
                command.append('commit')
            if args.suffix and args.commit and field=='[contenteditable]':
                with subprocess.Popen(command+['outside'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                        stderr=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW) as writing:
                    lines=[]
                    while line:=writing.stdout.readline():
                        lines.append(line)
                        if line.strip()==b'OUTSIDE':
                            page.evaluate("""()=>{document.querySelector('#status').textContent='已完成';
                                document.querySelector('#count').textContent='1'}""")
                            break
                    out,err=writing.communicate(b'changed\n',timeout=8)
                    test=subprocess.CompletedProcess(command,writing.returncode,b''.join(lines)+out,err)
            else:
                test = subprocess.run(command, timeout=15, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
            print('Probe exit',test.returncode, test.stdout.decode(locale.getencoding(),'replace'), test.stderr.decode(locale.getencoding(),'replace'))
            if test.returncode == 4 or not page.evaluate('document.hasFocus()'):
                raise RuntimeError("Synthetic host lost foreground. No write attempted.")
            test.check_returncode()
            if args.commit:
                changes = page.evaluate("samples")
                complete = [s for s in changes if len(s) >= 5]
                print("Events",len(changes), "complete edits", complete)
                assert complete == ['蓝图和蓝途', '蓝图和蓝图']
                assert page.locator("input,textarea,div").evaluate_all("xs=>xs.every(e=>(e.value??e.textContent)==='蓝图和蓝图')")
    finally:
        browser.close()
