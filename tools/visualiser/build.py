"""Build an isolated QA candidate. Never copy the candidate to the normal mod directory."""
import os
from pathlib import Path
import shutil
import subprocess

root=Path(__file__).resolve().parents[2]
qa=Path('/private/tmp/mb-prep-9e6f/auto44')
source=root/'mod/FM27MoneyballButton'
folder=qa/'reader'
if not (qa/'guard.sb').is_file() or not (qa/'shadow/FMAuto44.app').is_dir():
    raise SystemExit("Create a sandboxed disposable client first")
folder.mkdir(exist_ok=True)
for pattern in ('*.cs','*.tsv','moneyball-icon.png'):
    for path in source.glob(pattern):shutil.copyfile(path,folder/path.name)
for path in Path(__file__).resolve().parent.glob('*.cs'):shutil.copyfile(path,folder/path.name)
project=(source/'FM27MoneyballButton.csproj').read_text().replace('<AssemblyName>FM27MoneyballButton</AssemblyName>', '<AssemblyName>MatchQA</AssemblyName>')
assert '<AssemblyName>MatchQA</AssemblyName>' in project
(folder/'MatchQA.csproj').write_text(project)
# The test reader requests each subject's next fixture in the other club's
# reporting context. No change of manager. No modification to production code.
feed=folder/'PreparationFeed.cs'
text=feed.read_text()
needle='_stage=Stage.Teams;'
assert text.count(needle)==1
text=text.replace(needle,'''if(_game.Career=="visualiser-test")
                {
                    int subject=_game.ManagerTeam;
                    _game.ManagerTeam=_game.Opponent.Index;
                    if(System.IO.File.Exists(BoardQA.Dir+"crosscheck"))
                        CrossCheck(subject);
                }
                _stage=Stage.Teams;''')
extra='''
        private void CrossCheck(int id)
        {
            var team=new TeamReference(id);
            void Dump(string key,TypedValue value)=>
                System.IO.File.AppendAllText(BoardQA.Dir+"alternative.tsv",id+"\\t"+key+"\\t"+BoardQA.Describe(value)+"\\n");
            foreach(bool ip in new[]{true,false})
            {
                foreach(string path in new[]{"TeamReportLastTactic","TeamReportExpectedTactic","ProjectedLineup.TacticalPositions","Tactic.TacticalPositions","ProjectedLineup.FormationName"})
                    Request(team,path,v=>Dump(path+" "+ip,v),ip);
                Request(team,"LastFixture.PastMatchPlayerTacticData",v=>Dump("past "+ip,v),ip,teamContext:id);
                for(int i=0;i<11;i++)
                {
                    int index=i;
                    Request(team,"Tactic.PositionAvailableRoles",v=>Dump("activeMenu "+ip+" "+index,v),ip,index);
                    foreach(string field in new[]{"PositionRole","PositionFromTeamSelectionIndex","PositionAvailableRoles"})
                        Request(team,"ProjectedLineup."+field,v=>Dump(field+" "+ip+" "+index,v),ip,index);
                }
            }
            Request(team,"LastFixture.PastMatchOOPPlayerDataAvailable",v=>Dump("pastOOP",v),teamContext:id);
            foreach(string path in new[]{"ProjectedLineup.TacticalPositionsCombined","Tactic.TacticalPositionsCombined","ExpectedTactic"})
                Request(team,path,v=>Dump(path,v));
        }
'''
feed.write_text(text.replace('        private void ReadTactic(',extra+'        private void ReadTactic('))
# No archive workers, Moneyball UI hooks or normal plugin entry point in the candidate.
plugin=folder/'Plugin.cs'
text=plugin.read_text()
plugin.write_text(text[:text.index('[BepInPlugin')]+'''internal static class Plugin
{
    internal static ManualLogSource Logger;
    internal static string DirectoryPath => BoardQA.Dir;
}
'''+text[text.index('public class MoneyballButtonBehaviour'):])
subprocess.run(['dotnet','build',str(folder),'-c','Release','-o',str(qa/'staging'),'-p:UseSharedCompilation=false','-p:NuGetAudit=false','--disable-build-servers'],check=True)
print('Staged',qa/'staging/MatchQA.dll')
