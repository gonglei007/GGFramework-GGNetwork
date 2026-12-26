using System;
#if UNITY_INCLUDE_TESTS
using NUnit.Framework;
#endif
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
            Check(box.TryEnqueue(new Message(3)) == EnqueueResult.Full);
            Check(box.EnqueueDroppingOldest(new Message(3), out var removed) && removed == a);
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
        [Test] public void Contract() => OutboxScenarios.Run();

        static DurableOutbox<string> Open(Action<IReadOnlyList<string>> save, params string[] items) =>
            new DurableOutbox<string>(items, 2, 10, s => s, long.Parse, save);

        [Test]
        public void FullQueueAndDuplicatesAreDistinctAndNeverPersisted()
        {
            int writes = 0;
            var q = Open(_ => writes++, "1");
            q.Resolve(q.Head, false, 50);
            Assert.AreEqual(EnqueueResult.Added, q.TryEnqueue("2"));
            Assert.AreEqual(EnqueueResult.Duplicate, q.TryEnqueue("1"));
            Assert.AreEqual(EnqueueResult.Full, q.TryEnqueue("3"));
            Assert.Throws<InvalidOperationException>(() => q.Enqueue("3"));
            Assert.IsFalse(q.EnqueueDroppingOldest("2", out var evicted));
            Assert.IsNull(evicted);
            Assert.AreEqual(1, writes);
            Assert.AreEqual("1", q.Head);
            Assert.AreEqual(50, q.RetryAt);
        }

        [Test]
        public void OversizeRecoveryIsExplicit()
        {
            Assert.Throws<ArgumentException>(() => Open(_ => {}, "1", "2", "3"));
            Assert.AreEqual(2, Open(_ => {}, "1", "1", "2").Count);
        }

        [Test]
        public void EvictionResetsOnlyAfterCommitAndIgnoresOldAck()
        {
            bool fail = true;
            var q = Open(_ => { if (fail) throw new IOException(); }, "1", "2");
            var old = q.Head;
            q.Resolve(old, false, 55);
            string removed = null;
            Assert.Throws<IOException>(() => q.EnqueueDroppingOldest("3", out removed));
            Assert.IsNull(removed);
            Assert.AreSame(old, q.Head);
            Assert.AreEqual(55, q.RetryAt);
            fail = false;
            Assert.IsTrue(q.EnqueueDroppingOldest("3", out removed));
            Assert.AreSame(old, removed);
            Assert.AreEqual("2", q.Head);
            Assert.AreEqual(0, q.RetryAt);
            Assert.IsFalse(q.Resolve(old, false, 99));
            Assert.AreEqual(0, q.RetryAt);
        }

        [Test]
        public void ExpiringTailKeepsHeadDelayAndExpiringHeadClearsIt()
        {
            var q = Open(_ => {}, "2", "1");
            q.Resolve(q.Head, false, 77);
            q.Prune(long.MinValue);
            Assert.AreEqual(2, q.Count);
            q.Prune(11);
            Assert.AreEqual(1, q.Count);
            Assert.AreEqual(77, q.RetryAt);
            q.TryEnqueue("3");
            q.Prune(12);
            Assert.AreEqual("3", q.Head);
            Assert.AreEqual(0, q.RetryAt);
            q.Resolve(q.Head, false, 40);
            q.Prune(13);
            Assert.AreEqual(0, q.RetryAt);
        }

        [Test]
        public void ReentrantWriterCannotOverwriteTheOuterCommit()
        {
            DurableOutbox<string> q = null;
            q = Open(_ => q.Resolve(q.Head, true, 0), "1");
            Assert.Throws<InvalidOperationException>(() => q.Enqueue("2"));
            Assert.AreEqual("1", q.Head);
            Assert.AreEqual(1, q.Count);
        }
    }
#endif
}
