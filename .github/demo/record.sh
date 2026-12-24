#!/bin/bash
# Records a real walkthrough of the app in demo mode (sample cameras, no network).
set -x
LG=${1:-en}
mkdir -p out
T0=0
log(){ echo "$(awk -v a=$(date +%s.%N) -v b=$T0 'BEGIN{printf "%.2f", a-b}') $1" >> out/steps.txt; }
dump(){ adb shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; adb shell cat /sdcard/ui.xml > out/ui-$1.xml; }
tap(){ # tap the first element whose text equals $1 (translated), else contains it; one retry
 for try in 1 2; do
  dump "$2"
  xy=$(python3 - "$1" out/ui-$2.xml "$LG" <<'PY'
import sys,re,json,xml.etree.ElementTree as ET
want=sys.argv[1]; r=ET.parse(sys.argv[2]).getroot(); lg=sys.argv[3]
if lg!='en':
  try: want=json.load(open('app/src/main/assets/i18n/%s.json'%lg,encoding='utf-8')).get(want,want)
  except Exception: pass
nodes=list(r.iter('node'))
w=want.lower(); hit=[n for n in nodes if (n.get('text') or '').lower()==w] or [n for n in nodes if w in (n.get('text') or '').lower()]
if hit:
  a,b,c,d=map(int,re.findall(r'\d+',hit[0].get('bounds')))
  print((a+c)//2,(b+d)//2)
PY
)
  [ -n "$xy" ] && break; sleep 2
 done
  if [ -n "$xy" ]; then adb shell input tap $xy; log "tap $1"; else log "MISSING $1"; fi
}
shot(){ adb exec-out screencap -p > out/$1.png; }
adb install -r app/build/outputs/apk/debug/app-debug.apk
adb shell settings put system user_rotation 0
adb shell settings put system show_touches 1
adb shell pm clear com.totalcamfinder.app; adb shell am start -W -n com.totalcamfinder.app/com.lutonsec.camfinder.MainActivity --ez demo true --es lang $LG
sleep 5
adb shell screenrecord --bit-rate 8000000 --time-limit 175 /sdcard/demo.mp4 &
T0=$(date +%s.%N); sleep 1; log start
sleep 5; shot s1-list
tap "192.168.1.90" a; sleep 3; shot s2-actions
tap "Change IP / settings" b; sleep 2
dump c
python3 - out/ui-c.xml > /tmp/f <<'PY'
import sys,re,xml.etree.ElementTree as ET
for n in ET.parse(sys.argv[1]).getroot().iter('node'):
  if n.get('class')=='android.widget.EditText':
    a,b,c,d=map(int,re.findall(r'\d+',n.get('bounds'))); print((a+c)//2,(b+d)//2); break
PY
if [ -s /tmp/f ]; then adb shell input tap $(cat /tmp/f); adb shell input keyevent KEYCODE_MOVE_END; for i in 1 2; do adb shell input keyevent KEYCODE_DEL; done; adb shell input text 95; log "typed ip"; sleep 2; adb shell input keyevent KEYCODE_BACK; fi
sleep 3; shot s3-changeip
tap "Cancel" d; sleep 2
tap "192.168.1.64" e; sleep 2
tap "Reset help" f; sleep 5; shot s4-resethelp
tap "Close" g; sleep 2
tap "▼" g2; sleep 4; shot s4b-logins
tap "Close" g3; sleep 2
tap "Project" h; sleep 3; shot s5-projects
tap "New project" i; sleep 2
dump i2; python3 - out/ui-i2.xml > /tmp/f <<'PY'
import sys,re,xml.etree.ElementTree as ET
for n in ET.parse(sys.argv[1]).getroot().iter('node'):
  if n.get('class')=='android.widget.EditText':
    a,b,c,d=map(int,re.findall(r'\d+',n.get('bounds'))); print((a+c)//2,(b+d)//2); break
PY
[ -s /tmp/f ] && adb shell input tap $(cat /tmp/f); sleep 1
adb shell input text Warehouse; log "typed name"; sleep 2; adb shell input keyevent KEYCODE_BACK; sleep 1
tap "Create" j; sleep 3; shot s6-project
tap "Add current scan" k; sleep 7; shot s7-project-added
tap "Close" l; sleep 2
tap "Export" m; sleep 4; shot s8-export
tap "Export" n; sleep 8; shot s9-report
log end
sleep 2
adb shell pkill -INT screenrecord; sleep 4
adb pull /sdcard/demo.mp4 out/demo.mp4
mkdir -p res/$LG; mv out/* res/$LG/
ls -la res/$LG
