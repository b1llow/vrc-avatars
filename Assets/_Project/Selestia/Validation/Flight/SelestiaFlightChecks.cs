using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3A.Editor;
using F = ModularFlightModule;
using Object = UnityEngine.Object;

public static class SelestiaFlightChecks
{
    private static readonly StringBuilder Report = new StringBuilder();
    private static int count;
    private static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;

    [MenuItem("Selestia/Flight/Verify local build")]
    public static void Verify()
    {
        count=0; Report.Clear();
        GameObject baked = null;
        try
        {
            var scene = SceneManager.GetSceneByPath(SelestiaFlightSetup.Scene);
            if (!scene.isLoaded) scene = EditorSceneManager.OpenScene(SelestiaFlightSetup.Scene, OpenSceneMode.Additive);
            var avatar = scene.GetRootGameObjects().Single(root => root.name == "Selestia").GetComponent<VRCAvatarDescriptor>();
            string blueprint = avatar.GetComponent<PipelineManager>().blueprintId;
            Check(!string.IsNullOrWhiteSpace(blueprint),"Source has the existing avatar blueprint");
            baked = Object.Instantiate(avatar.gameObject);
            baked.name = "Selestia flight audit";
            AvatarPreviewBuild.RequireCompiled(baked);
            var descriptor=baked.GetComponent<VRCAvatarDescriptor>();
            Check(baked.GetComponent<PipelineManager>().blueprintId==blueprint,"Compiled blueprint matches source");
            Check(baked.GetComponentsInChildren<Transform>(true).All(t=>GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)==0),"All compiled avatar scripts resolve");
            var settings = descriptor.expressionsMenu.controls.Single(c=>c.name=="Avatar Settings").subMenu;
            SelestiaModularMenu.CheckFlightPlacement(avatar, descriptor);
            // The Fly menu, parameter and compiled rig checks are shared with every avatar family.
            foreach (var (passed, label) in F.CompiledChecks(baked, settings)) Check(passed, label);
            var rig=F.RequireRig(baked.transform);
            var altitude=rig.Find(F.Altitude).GetComponent<VRCPositionConstraint>();
            var fx=(AnimatorController)descriptor.baseAnimationLayers.Single(l=>l.type==VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
            var locomotion=(AnimatorController)descriptor.baseAnimationLayers.Single(l=>l.type==VRCAvatarDescriptor.AnimLayerType.Base).animatorController;
            var legs=locomotion.layers.Single(l=>l.name==F.PostureLayer);
            Check(legs.avatarMask.GetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftLeg) && !legs.avatarMask.GetHumanoidBodyPartActive(AvatarMaskBodyPart.Head),"Compiled posture mask only affects legs");
            Check(fx.layers.Any(l=>l.name=="Flight propulsion"),"Compiled FX contains flight propulsion");
            bool actualStates=fx.layers.SelectMany(l=>l.stateMachine.states).Any(s=>s.state.name=="Climbing");
            Check(actualStates,"Merged animator contains the lift state");
            var preview = new Runner(baked,fx);
            using(preview)
            {
                preview.Bool("IsLocal",true);
                preview.Step();
                Expect(preview,0,0,0,0,"Walking");
                preview.Int(F.Mode,1); preview.Step(); Expect(preview,1,0,0,0,"Free flight hover");
                Check(altitude.FreezeToWorld,"Level flight locks the altitude constraint");
                preview.Int(F.Height,1); preview.Step(); Expect(preview,0,1,0,0,"Ascending");
                Check(!altitude.FreezeToWorld,"Ascending releases the altitude constraint");
                preview.Float(F.Speed,0); preview.Step();
                float slow = rig.Find(F.Lift).GetComponent<BoxCollider>().center.y;
                preview.Float(F.Speed,1); preview.Step();
                Check(rig.Find(F.Lift).GetComponent<BoxCollider>().center.y > slow+.04f,"Climb strength increases with speed");
                preview.Bool(F.Cruise,true); preview.Step(); Expect(preview,0,1,1,0,"Ascending with cruise");
                float fast=rig.Find(F.Push).GetComponent<BoxCollider>().center.z;
                preview.Float(F.Speed,0); preview.Step();
                Check(rig.Find(F.Push).GetComponent<BoxCollider>().center.z < fast-.05f,"Cruise speed changes rear plate overlap");
                preview.Int(F.Mode,2); preview.Step(); Expect(preview,0,1,1,1,"Switch directly from free flight to broom");
                preview.Int(F.Height,0); preview.Step(); Expect(preview,1,0,1,1,"Broom level cruise");
                preview.Int(F.Height,2); preview.Step(); Expect(preview,0,0,1,1,"Descending with broom");
                preview.Bool("IsLocal",false); preview.Step(); Expect(preview,0,0,0,1,"Remote copy shows only the broom");
                preview.Bool("IsLocal",true); preview.Bool("InStation",true); preview.Step(); Expect(preview,0,0,0,0,"Station");
                preview.Bool("InStation",false); preview.Bool("AFK",true); preview.Step(); Expect(preview,0,0,0,0,"AFK");
                preview.Bool("AFK",false); preview.Bool(SelestiaExpressionControls.ManualAfk,true);
                preview.Step(); Expect(preview,0,0,0,0,"Manual AFK also suspends flight and stows the broom");
                preview.Bool(SelestiaExpressionControls.ManualAfk,false); preview.Int(F.Mode,0); preview.Step(); Expect(preview,0,0,0,0,"Landing");
                preview.Int(F.Mode,17); preview.Step(); Expect(preview,0,0,0,0,"Unknown mode");
            }
            using(var pose=new Runner(baked,locomotion))
            {
                int index=Array.FindIndex(locomotion.layers,l=>l.name==F.PostureLayer);
                var knee=baked.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                pose.Bool("Grounded",true); pose.Float("Upright",1); pose.Int("TrackingType",3); pose.Step();
                var walkingKnee=knee.localRotation;
                pose.Int("TrackingType",6); pose.Step();
                var fullBodyKnee=knee.localRotation;
                pose.Int("TrackingType",3); pose.Step();
                pose.Int(F.Mode,2); pose.Step();
                Check(pose.IsState(index,"Riding legs"),"Desktop and three-point tracking use riding pose");
                var ridingKnee=knee.localRotation;
                Check(Quaternion.Angle(ridingKnee,walkingKnee)>25,"The actual lower leg bends when mounting");
                pose.Int("TrackingType",6); pose.Step();
                Check(!pose.IsState(index,"Riding legs"),"Six-point tracking gives feet back to IK");
                float fullBodyDelta=Quaternion.Angle(knee.localRotation,fullBodyKnee);
                float riddenDelta=Quaternion.Angle(knee.localRotation,ridingKnee);
                Check(fullBodyDelta<15 && riddenDelta>25,"Switching to full-body tracking releases the mounted knee angle");
                var standLayer=locomotion.layers[index].stateMachine.states.Select(s=>s.state)
                    .Single(s=>s.name==F.ReturnFeet).behaviours.OfType<VRCAnimatorTrackingControl>().Single();
                Check(standLayer.trackingLeftFoot==VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType.Tracking
                    && standLayer.trackingRightFoot==VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType.Tracking,
                    "Full-body release explicitly returns both foot effectors to the VRChat IK solver");
                pose.Int("TrackingType",3); pose.Step();
                Check(pose.IsState(index,"Riding legs"),"Riding pose returns after tracking mode changes");
                pose.Int(F.Mode,0); pose.Step();
                Check(!pose.IsState(index,"Riding legs"),"Riding pose releases when flight is turned off");
                float walkDelta=Quaternion.Angle(knee.localRotation,walkingKnee);
                Check(walkDelta<15,"Dismounting restores the actual locomotion knee angle, delta "+walkDelta.ToString("F2")+" degrees");
            }
            CompareWalkingWithOriginal(avatar,baked,locomotion);
            PhysicsCheck(rig);
            using (var skins = new Runner(baked, fx))
                SelestiaSkins.Check(descriptor, skins.control, skins.graph);
            Check(true, "Skins switch face and body together and restore the authored materials");
            SelestiaExpressionChecks.Verify(descriptor,fx);
            Report.AppendLine("PASS "+count+" local checks. Unity CharacterController tests model the mechanism. VRChat client behaviour requires an in-world trial.");
            Debug.Log("SELESTIA_FLIGHT_CHECKS_PASSED "+count);
        }
        catch(Exception e) {Report.AppendLine(e.ToString()); throw;}
        finally
        {
            if(baked) Object.DestroyImmediate(baked);
            File.WriteAllText(Path.Combine(ProjectRoot,"flight-checks.txt"),Report.ToString());
        }
    }

    internal static void Check(bool ok,string message)
    {
        Report.AppendLine((ok?"PASS ":"FAIL ")+message);
        if(!ok) throw new InvalidOperationException(message);
        count++;
    }

    internal sealed class Runner : IDisposable
    {
        internal readonly PlayableGraph graph;
        internal readonly AnimatorControllerPlayable control;
        internal Transform rig;
        internal Runner(GameObject target,AnimatorController controller)
        {
            rig=F.FindRig(target.transform);
            var a=target.GetComponent<Animator>(); a.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            graph=PlayableGraph.Create("Flight controller check"); graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            control=AnimatorControllerPlayable.Create(graph,controller);
            var output=AnimationPlayableOutput.Create(graph,"Avatar",a); output.SetSourcePlayable(control);
            graph.Play(); Step();
        }
        internal void Step(int frames=32)
        {
            for(int frame=0;frame<frames;frame++) graph.Evaluate(1f/60);
        }
        internal void Bool(string key,bool value)=>control.SetBool(key,value);
        internal void Int(string key,int value)=>control.SetInteger(key,value);
        internal void Float(string key,float value)=>control.SetFloat(key,value);
        internal bool IsState(int layer,string state)=>control.GetCurrentAnimatorStateInfo(layer).shortNameHash==Animator.StringToHash(state);
        public void Dispose()
        {
            graph.Destroy();
        }
    }

    private static void Expect(Runner runner,int floor,int lift,int push,int broom,string label)
    {
        var expected=new[]{floor,lift,push,broom};
        var actual=new[]{F.Floor,F.Lift,F.Push,F.Broom}.Select(p=>runner.rig.Find(p).gameObject.activeSelf?1:0).ToArray();
        Check(actual.SequenceEqual(expected),label+" [floor lift push broom] = "+string.Join(" ",actual));
    }

    private static void CompareWalkingWithOriginal(VRCAvatarDescriptor source,GameObject current,AnimatorController locomotion)
    {
        var reference=Object.Instantiate(source.gameObject);
        try
        {
            Object.DestroyImmediate(F.RequireRig(reference.transform).gameObject);
            AvatarPreviewBuild.RequireCompiled(reference);
            var original=(AnimatorController)reference.GetComponent<VRCAvatarDescriptor>().baseAnimationLayers
                .Single(l=>l.type==VRCAvatarDescriptor.AnimLayerType.Base).animatorController;
            if(!original) original=AssetDatabase.LoadAssetAtPath<AnimatorController>(
                "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/Controllers/vrc_AvatarV3LocomotionLayer.controller");
            Check(original,"Original Selestia or SDK default locomotion is available for comparison");
            using(var before=new Runner(reference,original))
            using(var after=new Runner(current,locomotion))
            {
                var oldKnee=reference.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                var newKnee=current.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                foreach(var rig in new[]{before,after})
                {
                    rig.Bool("Grounded",true); rig.Int("TrackingType",3); rig.Float("Upright",1); rig.Step();
                }
                foreach(float velocity in new[]{0f,1.4f,3f})
                {
                    before.Float("VelocityZ",velocity); after.Float("VelocityZ",velocity);
                    float maxDifference=0;
                    for(int i=0;i<8;i++)
                    {
                        before.Step(); after.Step();
                        maxDifference=Mathf.Max(maxDifference,Quaternion.Angle(oldKnee.localRotation,newKnee.localRotation));
                    }
                    Check(maxDifference<5,"Original locomotion knee at speed "+velocity+" matches across eight samples, maximum difference "+maxDifference.ToString("F2")+" degrees");
                }
            }
        }
        finally {Object.DestroyImmediate(reference);}
    }

    private static void PhysicsCheck(Transform rig)
    {
        var scene=EditorSceneManager.NewPreviewScene();
        var previousSimulation=Physics.simulationMode;
        try
        {
            Physics.simulationMode=SimulationMode.Script;
            var physics=scene.GetPhysicsScene(); const float dt=1f/60;
            var avatar=new GameObject("Reference capsule"); SceneManager.MoveGameObjectToScene(avatar,scene);
            var cc=avatar.AddComponent<CharacterController>(); cc.height=1.6f; cc.radius=.2f;
            cc.center=Vector3.up*.8f; cc.skinWidth=.02f; cc.minMoveDistance=0; cc.stepOffset=.25f;
            var ground=new GameObject("Reference surface"); SceneManager.MoveGameObjectToScene(ground,scene);
            var g=ground.AddComponent<BoxCollider>(); g.size=new Vector3(100,.2f,100); g.center=Vector3.down*.1f;
            var drive=new GameObject("Follower"); SceneManager.MoveGameObjectToScene(drive,scene);
            BoxCollider Plate(string path)
            {
                var from=rig.Find(path).GetComponent<BoxCollider>();
                var child=new GameObject(from.name); child.transform.SetParent(drive.transform,false);
                var b=child.AddComponent<BoxCollider>(); b.size=Vector3.Scale(from.size,from.transform.lossyScale);
                b.center=Vector3.Scale(from.center,from.transform.lossyScale); return b;
            }
            var lift=Plate(F.Lift); var push=Plate(F.Push); var hold=Plate(F.Floor);
            float? fixedHeight=null;
            void Tick(int frames,float yaw=0)
            {
                for(int i=0;i<frames;i++)
                {
                    var pos=avatar.transform.position;
                    drive.transform.SetPositionAndRotation(pos,Quaternion.Euler(0,yaw,0));
                    hold.transform.position=new Vector3(pos.x,fixedHeight??pos.y,pos.z);
                    Physics.SyncTransforms(); physics.Simulate(dt);
                    cc.Move(Vector3.down*(9.81f*dt*dt));
                }
            }
            lift.enabled=push.enabled=hold.enabled=false;
            Tick(12);
            lift.center=new Vector3(0,.02f,0); lift.enabled=true;
            Tick(60); float raised=avatar.transform.position.y;
            Check(raised>.4f,"Reference capsule rises "+raised.ToString("F2")+" m in 60 steps");
            lift.enabled=false; fixedHeight=raised; hold.enabled=true;
            Tick(60);
            Check(Mathf.Abs(avatar.transform.position.y-raised)<.08f,"Reference capsule holds altitude");
            float z0=avatar.transform.position.z;
            push.center=new Vector3(0,.45f,-.22f); push.enabled=true; Tick(60);
            float slow=avatar.transform.position.z-z0;
            z0=avatar.transform.position.z; push.center=new Vector3(0,.45f,-.12f); Tick(60);
            float fast=avatar.transform.position.z-z0;
            Check(fast>slow+.2f && fast>.5f,"Reference capsule travels +Z at low and high throttle ("+slow.ToString("F2")+", "+fast.ToString("F2")+" m in 60 steps)");
            float x0=avatar.transform.position.x; Tick(60,90);
            Check(avatar.transform.position.x>x0+.5f,"A 90-degree steering turn redirects thrust to +X");
            hold.enabled=false; push.enabled=false; float preDrop=avatar.transform.position.y;
            Tick(60); Check(avatar.transform.position.y<preDrop-.08f,"With support released the reference capsule descends");
        }
        finally {Physics.simulationMode=previousSimulation; EditorSceneManager.ClosePreviewScene(scene);}
    }

    [MenuItem("Selestia/Flight/Build Windows bundle locally")]
    public static async void BuildWindows()
    {
        try
        {
            var scene=EditorSceneManager.OpenScene(SelestiaFlightSetup.Scene);
            var avatar=scene.GetRootGameObjects().Single(o=>o.GetComponent<VRCAvatarDescriptor>() && o.name=="Selestia");
            if(EditorUserBuildSettings.activeBuildTarget!=BuildTarget.StandaloneWindows64) throw new Exception("Expected Windows 64-bit build target");
            EditorWindow.GetWindow<VRCSdkControlPanel>();
            IVRCSdkAvatarBuilderApi builder=null;
            for(int i=0;i<40 && builder==null;i++) {await Task.Delay(250); VRCSdkControlPanel.TryGetBuilder(out builder);}
            if(builder==null) throw new Exception("VRChat SDK builder unavailable");
            if(Environment.GetCommandLineArgs().Contains("-installLocalTest"))
            {
                await builder.BuildAndTest(avatar);
                Debug.Log("SELESTIA_SDK_TEST_INSTALLED");
            }
            else
            {
                string path=await builder.Build(avatar);
                if(!File.Exists(path)) throw new IOException("SDK did not produce an avatar bundle");
                string target=Path.Combine(ProjectRoot,"Selestia-Flight-Windows.vrca");
                File.Copy(path,target,true);
                Debug.Log("SELESTIA_WINDOWS_BUNDLE "+new FileInfo(target).Length);
            }
            if(Application.isBatchMode) EditorApplication.Exit(0);
        }
        catch(Exception ex){Debug.LogException(ex); if(Application.isBatchMode) EditorApplication.Exit(1);}
    }
}
