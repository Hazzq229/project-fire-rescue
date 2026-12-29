using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

// Editor-only snapshots. Project the object targets and observed visual bones independently.
public class InteractionReferenceTests
{
    const string Scene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    bool sideApproach;
    float peakHold;
    string Folder => "Logs/MatchedInteraction/Technical/" + (sideApproach?"SideApproach/":"");
    const string Header = "name,lx,ly,lz,rx,ry,rz,activeL,activeR,pitch,offsetX,offsetY,offsetZ,aLx,aLy,aLz,aRx,aRy,aRz,contactRx,contactRy,contactRz,frame,seconds";
    const string Clips = "name,phase,frame,seconds,layer,layerWeight,state,clip,weight,guid,localID";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    // Both methods use the same world points. Sample each pair without advancing physics.
    struct Seat
    {
        public Vector3 left, right, offset;
        public bool two;
        public Seat(Vector3 l, Vector3 r, bool both=true, Vector3 local=default)
        {
            left=l; right=r; two=both; offset=local;
        }
    }

    class Observer
    {
        public readonly GameObject player;
        public readonly string name;
        public readonly MatchedManualSampler manual;
        readonly Transform left,right,chest;
        public Observer(GameObject owner,string task)
        {
            player=owner;
            name=Label(player,task);
            manual=new MatchedManualSampler(player.transform,name);
            var bones=player.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>(true);
            left=bones.Single(t=>t.name=="hand.L");
            right=bones.Single(t=>t.name=="hand.R");
            chest=bones.Single(t=>t.name=="spine.003");
        }
        public float Measure(List<string> log, string mode, string phase, float elapsed, float key, Seat? target, bool held)
        {
            Vector3 l=left.position, r=right.TransformPoint(target?.offset??Vector3.zero);
            var up=player.transform.InverseTransformDirection(chest.up);
            float pitch=Mathf.Atan2(-up.z,up.y)*Mathf.Rad2Deg;
            float dl=target.HasValue&&target.Value.two?Vector3.Distance(l,target.Value.left):float.NaN;
            float dr=target.HasValue?Vector3.Distance(r,target.Value.right):float.NaN;
            string V(Vector3 p)=>FormattableString.Invariant($"{p.x:R},{p.y:R},{p.z:R}");
            string goals=target.HasValue?V(target.Value.left)+","+V(target.Value.right):",,,,,";
            log.Add(FormattableString.Invariant($"{name},{mode},{phase},{Time.frameCount},{elapsed:F4},{key:F3},{held},{pitch:F4},{dl:R},{dr:R},{V(l)},{V(r)},{goals}"));
            return float.IsNaN(dl)?dr:Mathf.Max(dl,dr);
        }
    }

    readonly List<string> measurements=new List<string>{
        "case,mode,phase,frame,seconds,manual_frame,controller_held,pitch,left_m,right_m,lx,ly,lz,rx,ry,rz,glx,gly,glz,grx,gry,grz"
    };

    void Compare(Observer[] group, Seat?[] goals, bool[] held, float key, float elapsed, string phase, GameObject item=null)
    {
        bool lift=group[0].name.Contains("Badak") && Mathf.Abs(elapsed-1.9f)<.005f;
        bool photograph=lift||phase=="marker"||phase=="hold" && (Mathf.Abs(elapsed-5.9f)<.005f || Mathf.Abs(elapsed-1.9f)<.005f);
        void Photo(string method)
        {
            var player=group[0].player.transform;
            string task=group[0].name.Split('_')[1];
            if(item && task!="Tupai")
                File.AppendAllText(Folder+"clearance.csv",group[0].name+","+method+","+
                    VisualClearanceProbe.Measure(player.gameObject,item,task)+Environment.NewLine);
            var center=group.Aggregate(Vector3.zero,(s,o)=>s+o.player.transform.position)/group.Length+Vector3.up*.43f;
            var angle=task.Contains("Badak")?new Vector3(.15f,1.1f,2.5f):
                task=="Door" || task=="Lamp"?new Vector3(-1.75f,.5f,-.89f):
                sideApproach?new Vector3(-.65f,1.6f,2.7f):new Vector3(2f,.5f,.53f);
            var roots=group.Select(o=>o.player.transform.Find("CharacterAppearance")).ToArray();
            ManualComparisonTests.Expose(roots,center,player.TransformDirection(angle),group.Length==2?1.4f:1f,(sideApproach?"Side_":lift?"Pickup_":"")+group[0].name+"_"+method);
        }
        if(photograph) Photo("A");
        float peak=0;
        for(int i=0;i<group.Length;i++)
        {
            var value=group[i].Measure(measurements,"A",phase,elapsed,key,goals[i],held[i]);
            if(goals[i].HasValue) peak=Mathf.Max(peak,value);
        }
        try
        {
            foreach(var observer in group) observer.manual.Apply(key);
            if(photograph) Photo("E");
            for(int i=0;i<group.Length;i++)
            {
                float manual=group[i].Measure(measurements,"E",phase,elapsed,key,goals[i],held[i]);
                if(group[i].name.Contains("_Box")) Assert.Less(manual,.01f,group[i].name);
            }
        }
        finally { foreach(var observer in group) observer.manual.Restore(); }
        if(phase=="hold")
        {
            Assert.IsTrue(goals.All(s=>s.HasValue));
            peakHold=Mathf.Max(peakHold,peak);
        }
    }

    IEnumerator PairCycle(GameObject[] pair, string[] tasks, Component[] items, bool hose)
    {
        peakHold=0;
        var necks=pair.Select(p=>p.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>()
            .Single(b=>b.name=="spine.004")).ToArray();
        var rest=necks.Select(n=>n.localPosition).ToArray();
        var surfaceSamples=new List<float>();
        var actors=pair.Select(p=>C(p,"InteractionController")).ToArray();
        var group=pair.Select((p,i)=>new Observer(p,tasks[i])).ToArray();
        var goals=new Seat?[2];
        var attached=new bool[2];
        var survivor=hose?null:C(items[0].gameObject,"SideBySideSurvivorGrip");
        // These cues are fixed for the pair, never fitted to a measured hand contact.
        // Stretch the manual approach to the pickup clip's grab time, then play at 24 fps.
        float approach=hose?.32f:1.68f;
        int grab=hose?13:9;
        int letGo=hose?61:56;
        int holdTick=hose?85:285;
        int releaseTick=holdTick+50;
        for (int tick=-15; tick<=releaseTick+150; tick++)
        {
            if(tick==0)
                for(int i=0;i<2;i++) Call(actors[i],"BeginPickup",items[i]);
            if(tick==releaseTick)
            {
                Call(actors[0],"BeginPlaceDown");
                if(Read(actors[1],"HeldObject")!=null && !(bool)Read(actors[1],"IsPlacingDown"))
                    Call(actors[1],"BeginPlaceDown");
            }
            yield return null;
            string phase=tick<0?"rest":tick<holdTick?"pickup":tick<releaseTick?"hold":"release";
            float seconds=tick*Time.captureDeltaTime;
            float key=tick>=releaseTick ? Mathf.Min(hose?73:85,letGo+24f*(tick-releaseTick)*Time.captureDeltaTime) :
                seconds<approach?Mathf.Lerp(1,grab,seconds/approach):
                Mathf.Min(letGo,grab+(seconds-approach)*24f);
            for(int i=0;i<2;i++)
            {
                attached[i]=ReferenceEquals(Read(actors[i],"HeldObject"),items[i]);
                if(phase=="hold") Assert.IsTrue(attached[i],tasks[i]+" missing holder");
                if(tick>=0) Trace(pair[i],tasks[i],phase);
            }
            // After detachment the last world points measure departure from the hold.
            if(attached[0] && attached[1] && tick<releaseTick)
                for(int i=0;i<2;i++)
                {
                    if(!hose) Assert.AreEqual(tasks[i],"Badak"+Call(items[0],"GetRole",actors[i]));
                    goals[i]=hose?HoseSeat(pair[i],tasks[i],items[i].gameObject):GripSeat(pair[i],tasks[i],survivor);
                }
            if(tick==holdTick+5)
                for(int i=0;i<2;i++)
                    Sample(pair[i],tasks[i],items[i].gameObject,goals[i].Value.left,goals[i].Value.right,true,Vector3.zero);
            if (tick==holdTick+5)
                for (int i=0;i<2;i++)
                {
                    var obj=hose?GameObject.Find("Demo Hose Surface"):items[i].gameObject;
                    File.AppendAllText(Folder+"clearance.csv",group[i].name+",A,"+
                        VisualClearanceProbe.Measure(pair[i],obj,tasks[i])+Environment.NewLine);
                }
            if (tick==holdTick+5 && hose)
            {
                var surface=GameObject.Find("Demo Hose Surface").GetComponent<MeshFilter>();
                for (int i=0;i<2;i++)
                {
                    var gaps=new List<float>();
                    CooperativeHoseTests.CheckDemoContact(actors[i],(int)Read(items[i],"PickupSide"),surface,gaps);
                    surfaceSamples.AddRange(gaps);
                    File.AppendAllText(Folder+"surface.csv",group[i].name+","+
                        string.Join(",",gaps.Select(v=>FormattableString.Invariant($"{v:R}")))+Environment.NewLine);
                }
            }
            Compare(group,goals,attached,key,seconds,phase);
        }
        File.WriteAllLines(Folder+"paired_P"+(pair[0].name=="Player1"?1:2)+".csv",measurements);
        Assert.Less(peakHold,.04f,tasks[0]);
        if(hose)
        {
            Assert.AreEqual(8,surfaceSamples.Count);
            Assert.That(surfaceSamples,Has.All.InRange(-.015f,.008f),"Palm and finger contact");
        }
        else for(int i=0;i<2;i++)
            Assert.Less(Vector3.Distance(necks[i].localPosition,rest[i]),.00001f,"Neck after release");
        Assert.IsFalse(attached[0]||attached[1],tasks[0]+" still attached: "+string.Join(",",attached));
    }


    static object Read(object o,string n) => o.GetType().GetProperty(n,Flags).GetValue(o);
    static object Field(object o,string n) => o.GetType().GetField(n,Flags).GetValue(o);
    static object Call(object o,string n,params object[] a) =>
        o.GetType().GetMethods(Flags).Single(m=>m.Name==n && m.GetParameters().Length==a.Length &&
            m.GetParameters().Select((p,i)=>p.ParameterType.IsInstanceOfType(a[i])).All(v=>v)).Invoke(o,a);
    static Component C(GameObject o,string n) => o.GetComponentsInChildren<Component>(true).First(c=>c && c.GetType().Name==n);
    static string Label(GameObject player, string task) => (player.name=="Player1"?"Rubah_":"Kucing_")+task;
    static void Place(GameObject obj, Vector3 pos, Quaternion rot)
    {
        var rb=obj.GetComponent<Rigidbody>();
        obj.transform.SetPositionAndRotation(pos,rot);
        rb.position=pos; rb.rotation=rot;
        if(!rb.isKinematic) rb.velocity=rb.angularVelocity=Vector3.zero;
        Physics.SyncTransforms();
    }

    void Prepare(string file,string header,HashSet<string> cases)
    {
        var path=Folder+file;
        var previous=File.Exists(path)?File.ReadAllLines(path).Skip(1).Where(row=>!cases.Contains(row.Split(',')[0])).ToArray():Array.Empty<string>();
        File.WriteAllLines(path,new[]{header}.Concat(previous));
    }

    readonly List<string> clips=new List<string>();
    readonly HashSet<string> observed=new HashSet<string>();
    void Trace(GameObject player,string task,string phase)
    {
        string name=Label(player,task);
        var animator=player.GetComponent<Animator>();
        for(int layer=0;layer<animator.layerCount;layer++)
        {
            float w=layer==0?1:animator.GetLayerWeight(layer);
            if(w<=0) continue;
            void Record(AnimatorClipInfo[] infos,AnimatorStateInfo state)
            {
                foreach(var info in infos)
                {
                    if(!info.clip || info.weight<=0) continue;
                    string key=$"{name}/{phase}/{layer}/{state.fullPathHash}/{info.clip.GetInstanceID()}";
                    if(!observed.Add(key)) continue;
                    Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(info.clip,out string guid,out long local),info.clip.name);
                    clips.Add(FormattableString.Invariant($"{name},{phase},{Time.frameCount},{Time.time:R},{animator.GetLayerName(layer)},{w:R},{state.fullPathHash},{info.clip.name},{info.weight:R},{guid},{local}"));
                }
            }
            Record(animator.GetCurrentAnimatorClipInfo(layer),animator.GetCurrentAnimatorStateInfo(layer));
            if(animator.IsInTransition(layer)) Record(animator.GetNextAnimatorClipInfo(layer),animator.GetNextAnimatorStateInfo(layer));
        }
    }

    void Sample(GameObject player,string task,GameObject actualObject,Vector3 a,Vector3 b,bool twoHands,Vector3 offset)
    {
        var name=Label(player,task);
        var bones=player.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>(true);
        Transform Bone(string n)=>bones.Single(t=>t.name==n);
        Vector3 Local(Vector3 p)=>player.transform.InverseTransformDirection(p-player.transform.position);
        var l=twoHands?Local(a):Vector3.zero;
        var r=Local(b);
        var up=player.transform.InverseTransformDirection(Bone("spine.003").up);
        float pitch=Mathf.Atan2(-up.z,up.y)*Mathf.Rad2Deg;
        var left=Local(Bone("hand.L").position);
        var right=Local(Bone("hand.R").position);
        var contact=Local(Bone("hand.R").TransformPoint(offset));
        string V(Vector3 p)=>FormattableString.Invariant($"{p.x:R},{p.y:R},{p.z:R}");
        string row=FormattableString.Invariant($"{name},{V(l)},{V(r)},{(twoHands?1:0)},1,{pitch:R},{V(offset)},{V(left)},{V(right)},{V(contact)},{Time.frameCount},{Time.time:R}");
        Assert.IsFalse(row.Contains("NaN") || row.Contains("Infinity"),name);
        Trace(player,task,"contact");
        File.AppendAllText(Folder+"targets.csv",row+Environment.NewLine);
        if(task.StartsWith("Hose")||task.StartsWith("Badak")) return;
        float frame=task=="Lamp"?15:task=="Door"?22:25;
        Compare(new[]{new Observer(player,task)},new Seat?[]{new Seat(a,b,twoHands,offset)},
            new[]{twoHands},frame,0,"marker",actualObject);
    }

    Seat GripSeat(GameObject player,string task,Component provider)
    {
        var actor=C(player,"InteractionController");
        Assert.AreSame(provider.gameObject,((Component)Read(actor,"HeldObject")).gameObject,task);
        object[] args={actor,Vector3.zero,Vector3.zero};
        var v=typeof(Vector3).MakeByRefType();
        var method=provider.GetType().GetMethod("TryGetGripPoints",new[]{actor.GetType(),v,v});
        Assert.IsTrue((bool)method.Invoke(provider,args),task);
        bool swap=(bool)Field(C(player,"HeldObjectGripController"),"swapHands");
        return new Seat((Vector3)args[swap?2:1],(Vector3)args[swap?1:2]);
    }

    void Grip(GameObject player,string task,Component provider)
    {
        var g=GripSeat(player,task,provider);
        Sample(player,task,provider.gameObject,g.left,g.right,true,Vector3.zero);
    }

    // DemoHosePresentation uses separate seats on the visible tube and handle after
    // evaluating the driver rig. Reconstruct those seats before measuring the wrists.
    Seat HoseSeat(GameObject player,string task,GameObject station)
    {
        var grip=C(station,"CooperativeHoseGrip");
        Assert.AreSame(grip,Read(C(player,"InteractionController"),"HeldObject"));
        bool rear=Read(grip,"Role").ToString()=="Back";
        Assert.AreEqual(rear?"HoseBack":"HoseFront",task);
        var demo=Read(grip,"Presentation");
        var tube=Field(demo,"tube");
        var pose=Field(demo,rear?"rearPose":"frontPose");
        var support=(Vector3)Call(tube,"Contact",rear,true);
        int side=(int)Read(grip,"PickupSide");
        float reach=(float)Read(pose,"Reach");
        Vector3 Wrist(int sign)
        {
            if(!rear)return (Vector3)Call(pose,"FrontWrist",grip,support,sign);
            bool outside=sign==side;
            var centre=outside?(Vector3)Call(tube,"Contact",true,false):support;
            var offset=outside
                ? Vector3.Lerp(new Vector3(-.306f,-.090f,-.015f),new Vector3(-.290f,-.126f,0),reach)
                : Vector3.Lerp(new Vector3(-.186f, .088f, -.173f),new Vector3(-.126f,.093f,-.162f),reach);
            offset.x*=side;
            var rotation=(Quaternion)Read(tube,"RearTurn");
            return centre+rotation*player.transform.rotation*offset;
        }
        return new Seat(Wrist(-1),Wrist(1));
    }

    IEnumerator Pause(float seconds)
    {
        for(float end=Time.time+seconds;Time.time<end;)yield return null;
    }

    IEnumerator Lift(GameObject player,string task,Component item)
    {
        var actor=C(player,"InteractionController");
        Call(actor,"BeginPickup",item);
        yield return PickupFrames(player,task,item);
    }

    IEnumerator PickupFrames(GameObject player,string task,Component item)
    {
        var actor=C(player,"InteractionController");
        for(float end=Time.time+5; Time.time<end && (bool)Read(actor,"IsPickingUp");)
        {
            yield return null;
            Trace(player,task,"pickup");
        }
        Assert.AreSame(item,Read(actor,"HeldObject"),Label(player,task));
    }

    IEnumerator Lower(GameObject player,string task)
    {
        var actor=C(player,"InteractionController");
        Call(actor,"BeginPlaceDown");
        var animator=player.GetComponent<Animator>();
        bool Busy()=> (bool)Read(actor,"IsPickingUp") || animator.IsInTransition(0) ||
            animator.GetCurrentAnimatorStateInfo(0).IsName("Pickup");
        for(float end=Time.time+10;Time.time<end && Busy();)
        {
            yield return null;
            Trace(player,task,"lower");
        }
        if(Read(actor,"HeldObject")!=null)Call(actor,"ReleaseHeldObject");
        yield return Pause(.45f);
        Assert.IsNull(Read(actor,"HeldObject"),task);
    }

    IEnumerator Touch(GameObject player,bool lamp)
    {
        string task=lamp?"Lamp":"Door";
        var actor=C(player,"DoorInteractionController");
        var obj=GameObject.Find(lamp?"Props_Lamp_Interactive":"Demo_InteractiveDoor");
        var target=C(obj,lamp?"LampInteractable":"DoorInteractable");
        var point=lamp?(Transform)Call(target,"GetInteractionPoint",0):obj.transform.Find("ClosedFrontPoint");
        var p=point.position;
        if(lamp)p.y=.68f;
        Place(player,p,point.rotation);
        yield return Pause(.3f);
        bool before=lamp && (bool)Read(target,"IsOn");
        Call(actor,"TryInteract");
        Assert.AreSame(target,Read(actor,"ActiveTarget"),task);
        bool hit=false;
        for(float end=Time.time+4;Time.time<end && (bool)Read(actor,"IsInteractingWithObject");)
        {
            yield return null;
            Trace(player,task,hit?"return":"reach");
            if(hit || !(lamp?(bool)Read(target,"IsOn")!=before:(bool)Read(target,"IsMoving")))continue;
            var reach=C(player,"AdaptiveDoorReach");
            var offset=(Vector3)Field(reach,lamp?"fingertipLocal":"palmLocal");
            Vector3 goal;
            if(lamp)
            {
                var button=obj.transform.Find("LampSwitch").GetComponent<BoxCollider>();
                goal=button.transform.TransformPoint(button.center-Vector3.forward*button.size.z*.5f);
            }
            else goal=((Transform)Field(reach,"grip")).position;
            Sample(player,task,obj,Vector3.zero,goal,false,offset);
            hit=true;
        }
        Assert.IsTrue(hit,task);
        yield return Pause(.25f);
    }

    [UnityTest]
    public IEnumerator RubahFirst()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Capture(1);
    }

    [UnityTest]
    public IEnumerator KucingFirst()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Capture(2);
    }

    [UnityTest]
    public IEnumerator HoseSideRubah()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Capture(1,true);
    }

    [UnityTest]
    public IEnumerator HoseSideKucing()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Capture(2,true);
    }

    [UnityTearDown]
    public IEnumerator Exit()
    {
        if(Application.isPlaying)yield return new ExitPlayMode();
    }

    IEnumerator Capture(int first,bool lateral=false)
    {
        sideApproach=lateral;
        Directory.CreateDirectory(Folder);
        float original=Time.captureDeltaTime;
        Time.captureDeltaTime=.02f;
        try
        {
            yield return Pause(.6f);
            var main=GameObject.Find("Player"+first);
            var other=GameObject.Find("Player"+(3-first));
            var pair=new[]{main,other};
            var targets=new HashSet<string>(new[]{"Box15","Box20","Door","Lamp","HoseFront","Tupai","BadakBack"}.Select(n=>Label(main,n)));
            targets.Add(Label(other,"HoseBack"));targets.Add(Label(other,"BadakFront"));
            Prepare("targets.csv",Header,targets);
            Prepare("clips.csv",Clips,targets);
            Prepare("surface.csv","case,primary_pad_m,primary_fingers_m,other_pad_m,other_fingers_m",targets);
            Prepare("clearance.csv","case,mode,"+VisualClearanceProbe.Header,targets);
            foreach(int kg in new[]{15,20})
            {
                var box=GameObject.Find(kg==15?"Demo_Box_Blue":"Demo_Box_Red");
                var home=box.transform.position;
                var rotation=box.transform.rotation;
                var task="Box"+kg;
                Place(main,new Vector3(-10.1f,.68f,-.4f),Quaternion.identity);
                Place(box,new Vector3(-10.1f,home.y+.03f,.35f),Quaternion.identity);
                yield return Pause(.2f);
                yield return Lift(main,task,C(box,"Liftable"));
                yield return Pause(1.2f);
                Grip(main,task,C(box,"BoxGripProvider"));
                yield return Lower(main,task);
                Place(box,home,rotation);
            }
            yield return Touch(main,true);
            yield return Touch(main,false);

            var stations=new[]{GameObject.Find("HoseNozzle"),GameObject.Find("Hose_RearGrip")};
            var hoses=new[]{"HoseFront","HoseBack"};
            if(sideApproach)
            {
                for(int i=0;i<2;i++)
                {
                    var pos=stations[i].GetComponent<Rigidbody>().position-Vector3.right*(i==0?-.14f:.14f)-Vector3.forward*.42f;
                    pos.y=.68f;
                    Place(pair[i],pos,Quaternion.identity);
                }
                yield return PairCycle(pair,hoses,stations.Select(x=>C(x,"CooperativeHoseGrip")).ToArray(),true);
                yield break;
            }
            // Start in tandem at the live stations. Offset the approach angle to pick
            // up the front grip on the left and the rear grip on the right.
            var nozzle=stations[0].GetComponent<Rigidbody>().position;
            var rear=stations[1].GetComponent<Rigidbody>().position;
            var span=Vector3.ProjectOnPlane(nozzle-rear,Vector3.up);
            Assert.Greater(span.magnitude,.1f);
            var facing=Quaternion.AngleAxis(12f,Vector3.up)*Quaternion.LookRotation(span);
            var spacing=(float)Field(C(stations[0],"CooperativeFireHose"),"separation");
            var center=(nozzle+rear)*.5f-facing*Vector3.forward*.35f;
            center.y=.68f;
            for(int i=0;i<2;i++)
                Place(pair[i],center+facing*Vector3.forward*((.5f-i)*spacing),facing);
            yield return PairCycle(pair,hoses,stations.Select(x=>C(x,"CooperativeHoseGrip")).ToArray(),true);

            // Enter the next room only after the hose trial has ended.
            Place(main,new Vector3(-1.15f,.68f,.65f),Quaternion.identity);
            Place(other,new Vector3(-1.15f,.68f,-.4f),Quaternion.identity);
            var npc=C(GameObject.Find("Adaptive Animation System"),"DemoRoom2NpcController");
            for(float end=Time.time+7;Time.time<end && !(bool)Read(npc,"CollapseTriggered");) yield return null;
            Assert.IsTrue((bool)Read(npc,"CollapseTriggered"));
            yield return Pause(1.4f);
            var tupai=GameObject.Find("Demo_TupaiSurvivor");
            var badak=GameObject.Find("Demo_BadakSurvivor");
            var near=tupai.transform.position-Vector3.forward*.48f;
            near.y=.68f;
            Place(main,near,Quaternion.identity);
            yield return Pause(.15f);
            yield return Lift(main,"Tupai",C(tupai,"Liftable"));
            yield return Pause(.45f);
            Grip(main,"Tupai",C(tupai,"SurvivorGripProvider"));
            yield return Lower(main,"Tupai");
            yield return Pause(1.6f);
            Assert.IsFalse(main.GetComponent<Animator>().GetCurrentAnimatorStateInfo(0).IsName("Pickup"),"Tupai still placing");
            Place(tupai,new Vector3(4.2f,1f,-2.6f),Quaternion.identity);
            // Rebind the downed facing at the test mark, independent of the NPC's earlier patrol.
            var victim=C(badak,"VictimAI");
            Call(victim,"ReleaseGroundedFacingForCarry");
            Place(badak,new Vector3(4.8f,1.15f,0f),Quaternion.Euler(0,90,0));
            Call(victim,"SetDownedRotationLock",true);
            yield return Pause(.2f);
            Assert.Less(Quaternion.Angle(badak.transform.rotation,Quaternion.Euler(0,90,0)),.2f);
            for(int i=0;i<2;i++)
            {
                var side=badak.transform.right*(i==0?-1:1);
                var pos=badak.transform.position+side*.65f;
                pos.y=.68f;
                Place(pair[i],pos,Quaternion.LookRotation(-side));
            }
            yield return Pause(.2f);
            var team=C(badak,"CooperativeCarryObject");
            var tasks=new[]{"BadakBack","BadakFront"};
            yield return PairCycle(pair,tasks,new[]{team,team},false);
            var data=File.ReadAllLines(Folder+"targets.csv").Skip(1).Select(row=>row.Split(',')[0]);
            Assert.AreEqual(9,data.Count(targets.Contains));
            var depths=File.ReadAllLines(Folder+"clearance.csv").Skip(1).Select(r=>r.Split(','))
                .Where(r=>targets.Contains(r[0]) && r[1]=="A").ToArray();
            Assert.AreEqual(8, depths.Length);
            foreach (var row in depths)
                foreach (var depth in row.Skip(2))
                    Assert.AreEqual(0f,float.Parse(depth,System.Globalization.CultureInfo.InvariantCulture),
                        row[0]+" head or helmet overlap (m)");
        }
        finally
        {
            Time.captureDeltaTime=original;
            File.AppendAllLines(Folder+"clips.csv",clips);
        }
    }
}

