"""Questions that teach the built-in model to choose a built-in report or action before it writes a script.

The model gets data/report_chooser.txt and the question, and answers {"report": "<id>"} or {"report": "none"}.
  WORDINGS     what people ask for each report, trained
  NONE         requests that no report answers, trained
  EXAMPLES     which of the written script examples (training/examples/) a report answers; the others are "none"
  tests/eval/reports.csv   the fixed test set, never trained on, so every round is scored on the same questions

Many wordings were adapted from the training data of the OpenXClient assistant.

Run: python training/reports.py   (checks everything; exits non-zero on problems)
"""
import csv, json, random, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import examples as ex

ROOT = Path(__file__).resolve().parent.parent
SYSTEM = (ROOT / "data" / "report_chooser.txt").read_text(encoding="utf-8").replace("\r\n", "\n").strip()
CATALOG = {r["id"]: r for r in json.loads((ROOT / "data" / "reports.json").read_text(encoding="utf-8"))["reports"]}
CHOICES = re.findall(r"(?m)^- (\w+):", SYSTEM)
TEST = ROOT / "tests" / "eval" / "reports.csv"

WORDINGS = {
    "health": """
Which cameras are offline?|What cameras are down at the moment?|Any cameras offline?|List the offline cameras.|Are any cameras disconnected?
Show me which cameras have lost connection.|Which cams are not online?|How many cameras are offline right now?|Tell me which cameras are dead.
Which cameras have a problem?|Is anything wrong with the cameras?|Any camera issues right now?|Which cameras need attention?
List cameras that aren't working properly.|Camera problems?|Are all cameras healthy?|What is wrong with my cameras?|Run the camera health check.
Are all the cameras up?|Which cameras on REC1 are offline?|Is every camera responding?|Show cameras with errors.|Which cameras can't be reached?
Give me a health overview of the cameras.|Which cameras stopped working?""",
    "recorders": """
Are all recording servers connected?|Which recording servers are down?|Is any recording server offline?|Check the recording servers.
Any recorder not responding?|Which recorders are disconnected?|Recording servers down?|Status of the recording servers.|Is the failover server ready?
Which failover servers do we have and what do they cover?|Are my recorders running?|Show recording server and failover status.
Is a recorder currently failed over?|Are the recording servers healthy?|Can the system reach every recording server?|Recorder health please.
How are the recording servers doing?|Has a recording server gone down?""",
    "clocks": """
Do any cameras have the wrong time?|Are the camera clocks right?|Which cameras are out of sync?|Check the time on every camera.
Is the time on the cameras correct?|Which cameras are running fast or slow?|Camera time drift?|Are the cameras in sync with this computer's time?
Which cameras have a clock that is off by more than a few seconds?|Check camera time synchronisation.|The time stamps look wrong, which cameras are off?
Is NTP working on the cameras?|Compare the camera times with the server time.|Any cameras still on daylight saving time?|Verify the camera clocks.""",
    "open_alarms": """
Are there any alarms?|Show me the open alarms.|What alarms are new?|Anything in alarm right now?|Which alarms still need handling?
List alarms that nobody has closed.|How many alarms are waiting?|What's in the alarm list?|Alarms in progress?|Any high priority alarms open?
Show alarms on hold.|Are there unhandled alarms?|What alarms came in and are still open?|Current alarms please.|Is anything alarming at the moment?
Which alarms have not been acknowledged?""",
    "log": """
Any errors lately?|What went wrong last night?|Show the system log.|Who changed something today?|Who deleted the camera yesterday?
Show me the audit log.|What did the admins do in the last day?|Recent warnings?|Which rules fired in the last hour?|Show recent log entries.
Were there errors on the server this morning?|Who logged in to the system yesterday?|What has been changed in the last 3 days?
Has the system logged any problems this week?|Rule log for the last 4 hours.|Show me what users have been doing.|Look in the logs for errors.""",
    "storage": """
Are any storages full?|Which storage is nearly full?|Is any disk running out of space?|Check the storage.|Which recording drives are almost full?
Any storage problems?|Is any storage unavailable?|Storage full?|How much disk space is left?|How full are the recorders?|Show storage usage.
Do we have enough space left on the recording servers?|Disk usage report.|How much room is there for recordings?|What's the free space on REC1?
Are we about to run out of storage?|Show used and free space per storage.|How many terabytes are we using?|Is the media drive filling up?""",
    "retention": """
How many days of recordings do we have?|Are we keeping recordings long enough?|Which cameras don't reach their retention time?|How far back can I play each camera?
What is the oldest recording per camera?|What camera is using the most space?|Which camera uses the most storage?|Which cameras take up the most disk?
Which camera's recordings are the largest?|Who is eating my disk space?|Top cameras by disk usage.|Rank the cameras by storage used.
Which cameras have the most recorded data?|Did every camera record something today?|Which cameras have recorded nothing since yesterday?
Do we meet the 30 day retention requirement?|Is footage being deleted too early?|How long is video kept for each camera?|Biggest cameras by storage?""",
    "recording": """
Which cameras are not recording?|What cameras aren't recording right now?|Which online cameras are not recording at the moment?|Is every camera recording?
List cameras that are online but not recording.|Any cameras not recording now?|Which cameras are idle, not recording?|Which cameras have recording switched off?
Which cameras never record?|Where is recording disabled?|List the cameras with recording turned off.|Which cameras are set to not record?
Has anyone turned off recording on a camera?|Are all cameras recording at the moment?|Which cameras only show live and don't record?
Is recording on for all cameras?|Make sure everything is being recorded.""",
    "evidence": """
Which evidence is locked?|Show the evidence locks.|When do our evidence locks expire?|What footage is protected from deletion?|List bookmarks from this week.
Are there any evidence locks?|Which locks run out soon?|Show me recent bookmarks.|What has been bookmarked lately?|Who locked footage and until when?
How many evidence locks do we have?|Overview of protected footage.|Evidence lock list please.|Which recordings are kept as evidence?|Bookmarks of the last 30 days.""",
    "camera_report": """
Give me a camera report.|Download the camera report.|Camera report please.|Export a list of all cameras with their state.
I need a spreadsheet of every camera, its recording server and IP address.|Get me the report of all cameras and their frame rates.
Create a camera report for the audit.|Export the list of cameras to a spreadsheet.|Give me all cameras as a CSV.|Download the camera list for Excel.
Save the list of cameras as a file.|Camera list to excel please.|Make me a CSV of the cameras.|I want every detail of every camera in one file.
Full camera overview as a download.|Can I have the camera documentation for the customer?|Report on all cameras.""",
    "camera_streams": """
List cameras by resolution and FPS.|What resolutions are our cameras running at?|Which cameras are still on H.264?|How many cameras use H.265?
Which cameras are 4K?|What frame rates do the cameras use?|Group the cameras by codec.|Are all cameras on the same frame rate?|Which cameras have a low resolution?
Show the resolution of every camera.|Which cameras run at less than 10 fps?|Do any cameras still send MJPEG?|What quality are the cameras streaming in?
Break down the cameras by frame rate.|How many cameras are Full HD?|Overview of streams and codecs.""",
    "camera_models": """
Which camera brands and models do we have?|How many Axis cameras do we have?|What makes of camera are installed?|Count the cameras per manufacturer.
Which camera models are in use?|Show cameras by vendor.|Do we have any Hikvision cameras?|What types of cameras do we own?|Breakdown of camera brands.
How many different models are there?|Which manufacturer do we use the most?|List the camera models with how many of each.|What brand are our cameras?
Chart the cameras by make.|Are all our cameras Bosch?""",
    "firmware": """
Which cameras have old firmware?|What firmware are the cameras on?|Are all cameras of a model on the same firmware?|Which models run mixed firmware?
Firmware overview.|Show the firmware versions by model.|Do any cameras need a firmware update?|Which firmware versions are in use?
Is the firmware consistent across the Axis cameras?|List firmware per brand and model.|Which devices are behind on firmware?|Firmware version check.
How many firmware versions do we run?|Did the firmware update reach every camera?""",
    "naming": """
Do the camera names follow our standard?|Which cameras are named wrong?|Are there two cameras with the same name?|Check the camera names.
Find duplicate camera names.|Which names don't match our naming convention?|Do all cameras start with the site code?|Naming check please.
Are any camera names used twice?|Which cameras have a name that breaks the pattern?|Is the naming of the cameras consistent?|Check names against BLD-*-##.
List cameras not named like SYD-###.|Any cameras with sloppy names?""",
    "motion": """
Do all of my cameras have motion enabled?|Which cameras have motion detection off?|Show the motion detection settings.|What sensitivity do the cameras use for motion?
Is motion detection on everywhere?|Which cameras don't detect motion?|Motion settings overview.|List motion thresholds per camera.
Which cameras use manual motion sensitivity?|Are any cameras on keyframes only for motion?|Check motion detection on all cameras.|Where is motion detection switched off?
How is motion detection set up?|Compare the motion sensitivity of the cameras.""",
    "inventory": """
Hardware inventory.|List all hardware with its IP address.|I need the serial numbers of every camera.|What are the MAC addresses of the cameras?
Give me the asset list of all devices.|Show every device with its address and driver.|Export the hardware list.|What IP addresses do the cameras have?
Which hardware do we have on the network?|Can you pull a camera inventory?|List devices with model, serial and MAC.|Which drivers are the devices using?
Asset register for the insurance please.|Make a list of every encoder and camera with its IP.|Hand me an inventory for the maintenance contract.""",
    "device_counts": """
How many cameras do we have?|How many cameras are on each recording server?|How many devices are there in total?|Count the cameras per recorder.
How many microphones and speakers do we have?|Is the load spread evenly over the recording servers?|Which recorder has the most cameras?
Device totals please.|Number of cameras on REC2?|How big is this system?|How many hardware devices does each server have?|Give me the camera count.
How many inputs and outputs are there?|Total number of cameras per server.|How many cameras are recording on each server?""",
    "disabled": """
Which cameras are disabled?|What is switched off?|List the disabled devices.|Is any hardware disabled?|Show me everything that is turned off.
Which microphones are switched off?|Did someone disable a camera?|How many cameras are disabled?|Are there disabled devices we can clean up?
Which devices are not enabled?|Show disabled hardware.|Any cameras turned off in the system?|Which inputs are disabled?|List what isn't enabled.
Which cameras have been switched off?""",
    "licences": """
When does our licence expire?|Are we over our licence count?|How many camera licences are left?|What version of XProtect do we have licensed?
Is Care Plus still valid?|Are any devices unlicensed?|Show the license status.|How many device licenses are activated?|Do we have enough licences for 10 more cameras?
License overview.|Any cameras in the grace period?|Which product are we running, Corporate or Expert?|When do we need to renew?|Is everything licensed?
How many licences have we used?""",
    "access": """
Who has admin rights?|Who can access the system?|List all the roles.|Which roles are there and who is in them?|Who is an administrator?
Show me the role members.|Which users are in the Operators role?|Who can see the cameras?|Review user access.|What roles exist?|Who has full control?
List users and their roles.|Which groups have access to XProtect?|Are there too many administrators?|Roles and users overview.|Is jsmith an administrator?""",
    "basic_users": """
Which basic users exist?|List the basic users.|Are any basic users locked out?|Who has a local Milestone login?|Which accounts are not Windows accounts?
Show basic user status.|How many basic users are there?|Do we still have old basic accounts?|Which basic users can't sign in?|Non-AD users in the system?
Overview of the basic accounts.|Which local users are disabled?|Do we use basic users at all?""",
    "security": """
How secure are the cameras?|Run a security check.|Which cameras still use HTTP?|Which devices have not had a password change in a year?
Is all hardware on HTTPS?|Security audit please.|Which cameras have an old password?|Are the camera connections encrypted?|Any security risks in the hardware?
When were the camera passwords last changed?|Which devices talk in plain text?|Check the hardening of the devices.|Are we secure?
Which hardware isn't using a secure connection?""",
    "passwords": """
Do any cameras use a default password?|Which cameras share a password?|Are there cameras without a password?|Find weak camera passwords.
Is anything still on admin/admin?|Check the hardware passwords.|Which devices have a short password?|Are all camera passwords unique?
Any blank passwords on the hardware?|Do we use the same password everywhere?|Password audit of the cameras.|Which devices have an easy to guess password?
Are there factory passwords left?""",
    "rules": """
What rules do we have?|List the rules.|Which rules are switched on?|What happens when motion is detected?|Show every rule and what it does.
Which rules start recording?|Explain our rules.|Are any rules disabled?|Which rule triggers the alarm output?|How many rules are there?
What automations are set up?|Give me an overview of the rules.|Is there a rule that sends e-mail?|What starts each rule?""",
    "backup": """
Back up the configuration.|Make a backup of the system config.|Export the VMS settings.|Save the whole configuration to a file.|I want a config backup before the upgrade.
Can you back up XProtect?|Download the system configuration.|Take a copy of the settings before I change things.|Configuration export please.
Backup of rules, roles and cameras.|Zip up the config for me.|Save our setup in case something breaks.""",
    "snapshots": """
Show me every camera.|Can you show me snapshot of all of my cameras|What do the cameras see right now?|Show a live picture from all cameras.
Snapshot wall please.|Let me see all cameras at once.|Give me a quick look at every camera.|Live images from every camera.|Take a snapshot of each camera.
Show pictures of the cameras.|What does it look like on site at the moment?|Screenshots of all the cameras.|Are any of the pictures black or blurry?
I want to see all the cameras live.""",
    "playback": """
Are there gaps in the recordings of Lobby?|Did the Car Park camera record all night?|Check the recordings of Reception.|Was Gate 3 recording yesterday?
Is there footage missing from Dock 1?|How much of the last 24 hours did Lobby record?|Does the Entrance camera have recordings from today?
Show the recording sequences of Yard East.|When did the Server Room camera record in the last 4 hours?|Find holes in the recording of Loading Bay.
Did Stairwell B miss anything last week?|Verify that Canopy recorded over the weekend.|Has Front Desk been recording without interruption?""",
    "rename_cameras": """
Put SYD- in front of every camera name.|Rename all cameras to Level 3 - name.|Prefix every camera with MEL-.|Add (old) to the end of all the Lobby cameras.
Number the dock cameras Loading Bay 01, 02, 03.|Rename all the cameras on REC1 by a pattern.|I need to rename a lot of cameras.|Bulk rename the cameras.
Give every camera the prefix NZ-|Start all camera names with WH2-|Add - Indoor after the name of every camera on REC2.|Rename the new Axis cameras to Perimeter 1, 2, 3 and so on.
Change all the camera names to our new standard.""",
    "frame_rate": """
Set all cameras to 15 fps.|Put every camera on 10 fps.|Set the frame rate of all cameras to 25.|Lower the frame rate of all the cameras to 8.
Change every camera on REC1 to 12 frames per second.|I want to reduce the frame rate on a lot of cameras.|All Warehouse cameras to 20 fps please.
Bump all cameras up to 30 fps.|Drop the framerate on every camera to save storage.|Make all cameras record at 15 frames a second.
Set the fps of the Car Park cameras to 7.5.|Turn all cameras down to 5 fps.""",
    "new_role": """
Create a role that can only watch live.|Make a live-only role called Viewers.|New role Investigators with export rights.|Create a role called Night Guards.
Set up a role for playback only.|Add a role that may export video.|I need a role for contractors who can view live.|Create a role with no rights yet.
Make a new role Auditors with playback rights.|Create role Patrol that can view and play back.|Set up a live viewing role for reception staff.
New role for the police that may watch and export.""",
}

# Requests that need a script, a question back or no report at all.
NONE = """
Is the Lobby camera offline?|What is the IP address of the Car Park camera?|Rename Camera 12 to Side Gate.|Turn the Bike Shed camera off.|Disable Lobby and Reception.
Enable the Canteen camera again.|Set Canteen to 12 fps.|Change the resolution of Kitchen to 4K.|Set the GOP of Bike Shed to 60.|Delete the Canteen camera.
Delete all recordings of Kitchen.|Delete old cameras.|Add a new camera at 192.0.2.10.|Make a camera group called Food Court.|Put Kitchen into the Food Court group.
Remove Canteen from the Level 1 group.|Add jane and omar to the Supervisors role.|Kick paul out of the Contractors role.|Make jane an administrator.
Block the user temp1 from logging in.|Create a basic user called night1.|Reset the password of the basic user omar.|Delete the Monitors role.
Let the Guards role control PTZ cameras.|Change the password of all Axis cameras.|Restart recording server REC4.|Reboot every camera that is offline.
Set the retention of the Primary storage to 30 days.|Create a storage called Longterm on REC2.|Move the Warehouse cameras to the Longterm storage.
Increase the maximum size of the archive to 4 TB.|Turn on motion detection for the lobby camera.|Set the motion sensitivity of Yard to 40.|Switch recording on for Canteen.
Close all alarms older than a week.|Acknowledge the alarm from Gate 3.|Turn off the rule 'Record on motion'.|Create a rule that records Lobby from 8 to 5.
Restore the configuration from the backup.|Update the firmware of the Axis cameras.|Switch all cameras to HTTPS.|Activate the licences.|Sync the camera clocks with the server.
Extend the evidence lock on case 2207.|Bookmark Lobby at 3 pm.|Export the video of Reception from 2 to 3 pm.|Show the front door camera as it was at 2pm yesterday.
Show me a snapshot of Lobby.|Move the PTZ camera to preset 2.|Go to the home position on Car Park PTZ.|Which cameras have PTZ?|Which cameras have a microphone attached?
Which cameras are in the Perimeter group?|List the camera groups.|Show the views in Smart Client.|Create a view with four cameras.|Which user-defined events are there?
Trigger the event Lockdown.|List the generic events.|Which cameras support audio?|What is the exposure setting of Yard East?|Which cameras have edge storage?
Who is watching the Lobby camera right now?|How many people passed Gate 3 today?|Find the red car from yesterday.|Which plates did we see today?
What is the description of the Reception camera?|Which recording server is Lobby on?|Which cameras were added this month?|Where is the server's database?
What's the weather like?|Hello|Thanks, that worked.|Help|What can you do?|Who are you?|How do I add a camera in the Management Client?|What is a failover server?
What's the difference between live and playback rights?|Explain what retention means.|Yes|No, leave it.|Yes, use the second one.|D:\\Recordings|7 days and 500 GB|REC1
Now only the ones on REC2.|Sort that by name.|Do the same for Reception.|Run it again.|Why did that fail?|Show me the same list with the IP address added.|And the other server?
Write a script that lists all inputs.|Give me the PowerShell for changing a camera name.|Show me the properties of a camera object.|Use Get-VmsCamera to list the names only.
List all cameras with their name and whether they are enabled.|Show the names of the first ten cameras.|Rename the recording server to REC-SYD.|Email this to my boss.
Set the live stream of all cameras to stream 2.|Turn the infrared off on all cameras.|Which cameras have a fisheye lens?|Set the time zone of the cameras.
Clear the alarm list.|Remove all disabled cameras.|Enable all disabled microphones.|Rename the role Guards to Security.|Copy the role Operators.|Mute all the speakers.
Number of cameras in every group?|Give me the camera count of each group.|How many cams per camera group?|Total cameras per group and subgroup.
Camera count by group, not by server.|How many cameras are in the Car Parks group?|Show the group tree.|Which group has the fewest cameras?""".strip()

# Written examples (training/examples/) that a report answers.
EXAMPLES = {
    "Get-AlarmLine": "open_alarms", "Get-CurrentDeviceStatus": "health",
    "Get-EvidenceLock": "evidence", "Get-PlaybackInfo": "retention", "Get-VideoDeviceStatistics": "retention", "Get-VmsBasicUser": "basic_users",
    "Get-VmsCameraReport": "camera_report", "Get-VmsDeviceStreamSetting": "camera_report", "Get-VmsFailoverGroup": "recorders",
    "Get-VmsFailoverRecorder": "recorders", "Get-VmsHardwarePassword": "passwords", "Get-VmsLicenseDetails": "licences",
    "Get-VmsLicensedProducts": "licences", "Get-VmsSystemLicense": "licences", "Get-VmsLog": "log", "Get-VmsRule": "rules", "Test-Playback": "retention",
}
# A report comes close, so either answer would do: not trained, not tested.
UNCLEAR = {
    "Get-AlarmStatistics", "Get-ItemState", "Get-VmsHardware", "Get-VmsLicenseInfo", "Get-VmsLicenseOverview", "New-AlarmOrder", "New-AlarmCondition", "Get-VmsMicrophone", "Get-VmsRecordingServer", "Get-VmsRoleMember", "Get-VmsStorageRetention",
    "Get-VmsArchiveStorage", "ConvertFrom-Snapshot", "Resize-Image", "Get-VmsCameraMotion", "Find-ConfigurationItem", "Get-ConfigurationItem",
    "Get-HardwareSetting", "Get-VmsRoleOverallSecurity", "Get-VmsDeviceStatus", "Get-IServerCommandService", "Export-VmsHardware", "Get-VmsRole",
    "ConvertFrom-ConfigurationItem", "Get-VmsCamera", "Get-VmsMetadata", "Get-VmsInput", "Get-VmsOutput", "Get-VmsDevice", "Get-VmsHardwareDriver", "Get-VmsRoleClaim",
    "Clear-VmsCache", "Get-VmsParentItem", "New-VmsRole", "Copy-VmsRole", "Find-XProtectDevice",
}

def split(text):
    return [q.strip() for line in text.strip().splitlines() for q in line.split("|") if q.strip()]

def prompt(question):
    """The exact text the app sends (LocalLlm.ChooserPrompt in Llm.cs)."""
    return (f"<|im_start|>system\n{SYSTEM}<|im_end|>\n<|im_start|>user\n{question}<|im_end|>\n"
            "<|im_start|>assistant\n<think>\n\n</think>\n\n")

def test_rows():
    with open(TEST, encoding="utf-8", newline="") as f:
        return [(r["question"], r["report"]) for r in csv.DictReader(f)]

def written():
    """(question, report, split) for the written script examples; every 10th is held out, as in build_dataset.py."""
    for n, e in enumerate(ex.load()):
        if e["command"] not in UNCLEAR:
            yield e["question"], EXAMPLES.get(e["command"], "none"), "eval" if n % 10 == 9 and not e["extra"] else "train"

def rows():
    """Rows for train_lora.py and score_reports.py, prompt included."""
    r = random.Random(7)
    train = [(q, rep) for rep, text in WORDINGS.items() for q in split(text)] + [(q, "none") for q in split(NONE)]
    train += [(q, rep) for q, rep, s in written() if s == "train"]
    # A quarter the way people type: no capital, no full stop.
    train = [((q[0].lower() + q[1:]).rstrip("?.") if r.random() < .25 and len(q) > 1 else q, rep) for q, rep in train]
    test = test_rows() + [(q, rep) for q, rep, s in written() if s == "eval"]
    for kind, items in (("train", train), ("test", test)):
        for n, (q, rep) in enumerate(items, 1):
            yield {"id": f"report-{kind}-{n}", "split": kind, "source": "reports", "question": q, "prompt": prompt(q), "answer": {"report": rep}}

def key(q):
    return re.sub(r"[^\w]+", " ", q.lower()).strip()

def problems():
    out = [f"report_chooser.txt names {c}, which is not in reports.json" for c in CHOICES if c not in CATALOG]
    out += [f"{r['id']} is missing from report_chooser.txt" for r in CATALOG.values() if not r["changes"] and r["id"] not in CHOICES]
    out += [f"no wordings for {c}" for c in CHOICES if c not in WORDINGS]
    commands = {e["command"] for e in ex.load()}
    seen = {}
    for row in rows():
        rep, k = row["answer"]["report"], key(row["question"])
        if rep != "none" and rep not in CHOICES:
            out.append(f"{row['id']}: unknown report {rep}")
        if k in seen:
            out.append(f"asked twice: {row['question']} ({seen[k]}, {row['id']})")
        seen[k] = row["id"]
    out += [f"no written example for {c}" for c in (set(EXAMPLES) | UNCLEAR) - commands]
    return out

if __name__ == "__main__":
    bad = problems()
    print("\n".join(bad))
    if "--out" in sys.argv:
        folder = Path(sys.argv[sys.argv.index("--out") + 1])
        folder.mkdir(parents=True, exist_ok=True)
        for kind in ("train", "test"):
            with open(folder / f"reports-{kind}.jsonl", "w", encoding="utf-8") as f:
                f.writelines(json.dumps(x, ensure_ascii=False) + "\n" for x in rows() if x["split"] == kind)
    n = {k: [x for x in rows() if x["split"] == k] for k in ("train", "test")}
    print(", ".join(f"{len(v)} {k} questions ({sum(x['answer']['report'] == 'none' for x in v)} none)" for k, v in n.items()) + f", {len(bad)} problems")
    sys.exit(1 if bad else 0)
