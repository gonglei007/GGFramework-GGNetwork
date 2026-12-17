using System;
using System.Collections.Generic;
using System.IO;

namespace GGFramework.GGNetwork.Outbox.Tests
{
    public static class OutboxScenarios
    {
        sealed class Message
        {
            public readonly int Id;
            public Message(int id) { Id=id; }
        }
        static void Check(bool ok) { if (!ok) throw new Exception("Outbox contract failed."); }
        public static void Run()
        {
            bool locked=false;
            IReadOnlyList<Message> disk=Array.Empty<Message>();
            DurableOutbox<Message> Open() => new DurableOutbox<Message>(disk,2,10,m=>m.Id.ToString(),m=>m.Id,rows=>{
                if (locked) throw new IOException();
                disk=rows;
            });
            var box=Open();
            var a=new Message(1);
            Check(box.Enqueue(a) && !box.Enqueue(new Message(1)));
            locked=true;
            try { box.Enqueue(new Message(2)); throw new Exception(); } catch (IOException) {}
            Check(box.Count==1 && Open().Head==a);
            locked=false;
            box.Enqueue(new Message(2));
            box.Enqueue(new Message(3));
            Check(box.Count==2 && box.Head.Id==2 && !box.Resolve(a,true,0));
            box=Open();
            var head=box.Head;
            Check(box.Resolve(head,false,55) && box.RetryAt==55 && box.Count==2);
            locked=true;
            try { box.Resolve(head,true,0); throw new Exception(); } catch (IOException) {}
            Check(box.Head==head && Open().Count==2);
            locked=false;
            Check(box.Resolve(head,true,0) && !box.Resolve(head,true,0));
            box.Prune(12);
            Check(box.Count==1);
            box.Prune(13);
            Check(Open().Count==0);
        }
    }
#if UNITY_INCLUDE_TESTS
    public sealed class OutboxTests
    {
        [NUnit.Framework.Test] public void Contract() => OutboxScenarios.Run();
    }
#endif
}
