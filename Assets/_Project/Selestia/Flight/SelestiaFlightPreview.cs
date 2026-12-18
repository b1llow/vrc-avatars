using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

public static class SelestiaFlightPreview
{
    public static void Run()
    {
        var scene=EditorSceneManager.OpenScene(SelestiaFlightSetup.Scene);
        var avatar=scene.GetRootGameObjects().Single(o=>o.name=="Selestia" && o.GetComponent<VRCAvatarDescriptor>());
        var model=Object.Instantiate(avatar);
        var graph=PlayableGraph.Create("Broom preview");
        var display=EditorSceneManager.NewPreviewScene();
        RenderTexture target=null;
        var garbage=new List<Object>();
        var oldTarget=RenderTexture.active;
        try
        {
            AvatarPreviewBuild.RequireCompiled(model);
            var descriptor=model.GetComponent<VRCAvatarDescriptor>();
            var animator=model.GetComponent<Animator>(); animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            AnimatorControllerPlayable Play(VRCAvatarDescriptor.AnimLayerType type)
            {
                var c=(AnimatorController)descriptor.baseAnimationLayers.Single(x=>x.type==type).animatorController;
                return AnimatorControllerPlayable.Create(graph,c);
            }
            var body=Play(VRCAvatarDescriptor.AnimLayerType.Base); var fx=Play(VRCAvatarDescriptor.AnimLayerType.FX);
            var mix=AnimationLayerMixerPlayable.Create(graph,2);
            graph.Connect(body,0,mix,0); mix.SetInputWeight(0,1);
            graph.Connect(fx,0,mix,1); mix.SetInputWeight(1,1);
            var fxMask=new AvatarMask(); garbage.Add(fxMask);
            for(int i=0;i<(int)AvatarMaskBodyPart.LastBodyPart;i++) fxMask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i,false);
            fxMask.AddTransformPath(model.transform,true);
            mix.SetLayerMaskFromAvatarMask(1,fxMask);
            var output=AnimationPlayableOutput.Create(graph,"Preview",animator); output.SetSourcePlayable(mix);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual); graph.Play(); graph.Evaluate(.016f);
            body.SetInteger("TrackingType",3); body.SetBool("Grounded",true); body.SetFloat("Upright",1);
            body.SetInteger(ModularFlightModule.Mode,2); fx.SetInteger(ModularFlightModule.Mode,2); fx.SetBool("IsLocal",true);
            for(int frame=0;frame<75;frame++) graph.Evaluate(1f/60f);
            var rig=ModularFlightModule.RequireRig(model.transform);
            var broom=rig.Find(ModularFlightModule.Broom);
            if(!broom.gameObject.activeInHierarchy) throw new Exception("Compiled FX did not show the broom");
            // Bring the constraint to its compiled hip source in the edit-mode fixture.
            broom.parent.position=animator.GetBoneTransform(HumanBodyBones.Hips).position;
            Bounds? all=null;
            var live=model.GetComponentsInChildren<Renderer>(false).Where(r=>r.enabled).ToArray();
            foreach(var src in live)
            {
                Mesh mesh;
                if(src is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    mesh=new Mesh{indexFormat=skin.sharedMesh.indexFormat}; skin.BakeMesh(mesh,false); garbage.Add(mesh);
                }
                else if(src is MeshRenderer && src.GetComponent<MeshFilter>()) mesh=src.GetComponent<MeshFilter>().sharedMesh;
                else continue;
                if(!mesh || mesh.vertexCount==0) continue;
                var snap=new GameObject(src.name); SceneManager.MoveGameObjectToScene(snap,display);
                snap.transform.SetPositionAndRotation(src.transform.position,src.transform.rotation); snap.transform.localScale=src.transform.lossyScale;
                snap.AddComponent<MeshFilter>().sharedMesh=mesh;
                var r=snap.AddComponent<MeshRenderer>(); r.sharedMaterials=src.sharedMaterials;
                r.shadowCastingMode=ShadowCastingMode.Off; r.receiveShadows=false;
                r.sortingOrder=src.sortingOrder;
                mesh.RecalculateBounds();
                var b=all??r.bounds; b.Encapsulate(r.bounds); all=b;
            }
            Vector3 hips=animator.GetBoneTransform(HumanBodyBones.Hips).position;
            var head=animator.GetBoneTransform(HumanBodyBones.Head).position;
            Debug.Log("BROOM_VISUAL hips="+hips+" head="+head+" bounds="+all+" thighs/feet="+animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).position+"/"+animator.GetBoneTransform(HumanBodyBones.LeftFoot).position);
            var cgo=new GameObject("Broom portrait"); SceneManager.MoveGameObjectToScene(cgo,display);
            var camera=cgo.AddComponent<Camera>(); camera.scene=display; camera.orthographic=true;
            camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=new Color(.17f,.19f,.26f);
            camera.nearClipPlane=.05f; camera.farClipPlane=14; camera.allowMSAA=true;
            camera.orthographicSize=.99f; camera.aspect=1.25f;
            Vector3 frameCenter=hips+new Vector3(0,.10f,-.055f);
            camera.transform.position=frameCenter+new Vector3(3.3f,.7f,2.0f); camera.transform.LookAt(frameCenter);
            foreach(var side in new[]{new Vector3(2,3,3),new Vector3(-2,1,-1)})
            {
                var lgo=new GameObject("Portrait light"); SceneManager.MoveGameObjectToScene(lgo,display);
                var light=lgo.AddComponent<Light>(); light.type=LightType.Directional;
                light.intensity=side.x>0?1.05f:.60f; light.shadows=LightShadows.None; light.transform.forward=-side.normalized;
            }
            target=new RenderTexture(1000,800,24,RenderTextureFormat.ARGB32){antiAliasing=4}; target.Create();
            camera.targetTexture=target; camera.Render(); RenderTexture.active=target;
            var image=new Texture2D(1000,800,TextureFormat.RGB24,false); garbage.Add(image);
            image.ReadPixels(new Rect(0,0,1000,800),0,0); image.Apply();
            string file=Path.Combine(Directory.GetParent(Application.dataPath).FullName,"broom-preview.png");
            File.WriteAllBytes(file,image.EncodeToPNG()); camera.targetTexture=null;
        }
        finally
        {
            RenderTexture.active=oldTarget;
            if(target){target.Release();Object.DestroyImmediate(target);}
            graph.Destroy(); EditorSceneManager.ClosePreviewScene(display);
            foreach(var obj in garbage) Object.DestroyImmediate(obj);
            Object.DestroyImmediate(model);
        }
    }
}
