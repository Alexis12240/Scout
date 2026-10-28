using Scout.Core;

internal static class Program
{
 static int checks;
 static TaskCompletionSource Barrier()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
 static void Check(bool condition,string text){if(!condition)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
 static async Task Reject<T>(Func<Task> action,string text) where T:Exception
 {try{await action();}catch(T){Check(true,text);return;}throw new Exception("No se propagó: "+text);}
 static async Task Main()
 {
  var pipeline=new SemanticBatchPipeline();var save1Started=Barrier();var releaseSave1=Barrier();var save2Started=Barrier();int active=0,maxActive=0,completed=0;
  await pipeline.QueueSaveAsync(async token=>{int current=Interlocked.Increment(ref active);maxActive=Math.Max(maxActive,current);save1Started.SetResult();await releaseSave1.Task;Interlocked.Decrement(ref active);Interlocked.Increment(ref completed);},default);
  await save1Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
  bool encoded2=false;await Task.Run(()=>encoded2=true);
  Check(encoded2&&!releaseSave1.Task.IsCompleted&&completed==0,"La inferencia 2 puede terminar antes de terminar el guardado 1");
  var queued2=pipeline.QueueSaveAsync(token=>{int current=Interlocked.Increment(ref active);maxActive=Math.Max(maxActive,current);save2Started.SetResult();Interlocked.Decrement(ref active);Interlocked.Increment(ref completed);return Task.CompletedTask;},default);
  Check(!queued2.IsCompleted&&!save2Started.Task.IsCompleted,"Encolar otro checkpoint espera al escritor previo");
  releaseSave1.SetResult();await queued2;await pipeline.FlushAsync();
  Check(maxActive==1&&completed==2&&active==0,"Solo hay un escritor y Flush observa ambos checkpoints");
  await pipeline.DisposeAsync();await pipeline.DisposeAsync();
  await Reject<ObjectDisposedException>(()=>pipeline.QueueSaveAsync(_=>Task.CompletedTask,default),"Después de Dispose no se aceptan guardados");

  var fail=new SemanticBatchPipeline();var failingStarted=Barrier();var releaseFailure=Barrier();bool nextCalled=false;
  await fail.QueueSaveAsync(async _=>{failingStarted.SetResult();await releaseFailure.Task;throw new IOException("checkpoint failed");},default);await failingStarted.Task;
  var blocked=fail.QueueSaveAsync(_=>{nextCalled=true;return Task.CompletedTask;},default);releaseFailure.SetResult();
  await Reject<IOException>(()=>blocked,"Fallo de checkpoint previo se propaga antes de encolar otro");
  Check(!nextCalled,"Un guardado fallido no permite iniciar el siguiente");
  await fail.DisposeAsync();
  await Reject<IOException>(()=>Task.Run(fail.ThrowIfFailed),"Check conserva el fallo ya observado para las fronteras de inferencia");

  var completedFailure=new SemanticBatchPipeline();var knownFailure=Barrier();
  await completedFailure.QueueSaveAsync(_=>{knownFailure.SetResult();throw new IOException("late save failure");},default);await knownFailure.Task;
  // Flush, rather than a sleep, establishes that the asynchronous writer ended.
  await Reject<IOException>(()=>completedFailure.FlushAsync(),"Flush propaga fallo del último lote");await completedFailure.DisposeAsync();

  using(var cancellation=new CancellationTokenSource())
  {
   var cancelPipeline=new SemanticBatchPipeline();var entered=Barrier();var release=Barrier();bool cancelledWrite=false;
   await cancelPipeline.QueueSaveAsync(async _=>{entered.SetResult();await release.Task;},default);await entered.Task;
   cancellation.Cancel();var cancelledQueue=cancelPipeline.QueueSaveAsync(_=>{cancelledWrite=true;return Task.CompletedTask;},cancellation.Token);
   Check(!cancelledQueue.IsCompleted,"Cancelar el siguiente lote no abandona un checkpoint en vuelo");
   release.SetResult();await Reject<OperationCanceledException>(()=>cancelledQueue,"Tras drenar se respeta la cancelación sin otro write");
   Check(!cancelledWrite,"No se inicia un guardado nuevo con token cancelado");
   await cancelPipeline.QueueSaveAsync(_=>{completed++;return Task.CompletedTask;},default);await cancelPipeline.DisposeAsync();
   Check(completed==3,"Se puede reanudar tras cancelar un encolado que no empezó");
  }
  using(var cancellation=new CancellationTokenSource())
  {
   var cancelPipeline=new SemanticBatchPipeline();var entered=Barrier();bool stopped=false;
   await cancelPipeline.QueueSaveAsync(async token=>{entered.SetResult();try{await Task.Delay(Timeout.Infinite,token);}finally{stopped=true;}},cancellation.Token);await entered.Task;cancellation.Cancel();
   await Reject<OperationCanceledException>(()=>cancelPipeline.FlushAsync(),"Cancelación de guardado activo se espera y se propaga");await cancelPipeline.DisposeAsync();Check(stopped,"El escritor cancelado terminó antes de salir");
  }
  var stale=new SemanticBatchPipeline();bool current=true,wrote=false;var inspect=Barrier();var continueCheck=Barrier();
  await stale.QueueSaveAsync(async token=>{inspect.SetResult();await continueCheck.Task;token.ThrowIfCancellationRequested();if(current)wrote=true;},default);await inspect.Task;current=false;continueCheck.SetResult();await stale.DisposeAsync();
  Check(!wrote,"El callback puede rechazar firma obsoleta inmediatamente antes del write");

  var snapshot=new SemanticBatchPipeline();var snapshotEntered=Barrier();var readSnapshot=Barrier();float saved=0;float[][] vectors=Enumerable.Range(0,8).Select(_=>new float[256]).ToArray();vectors[0][0]=1;
  await snapshot.QueueSaveAsync(vectors,async (copy,_)=>{snapshotEntered.SetResult();await readSnapshot.Task;saved=copy[0][0];},default);await snapshotEntered.Task;vectors[0][0]=99;readSnapshot.SetResult();await snapshot.DisposeAsync();
  Check(saved==1,"El overload acotado conserva copia propia mientras se infiere el siguiente lote");
  await using(var budget=new SemanticBatchPipeline())
  {
   await Reject<ArgumentException>(()=>budget.QueueSaveAsync(new float[9][],(_,_)=>Task.CompletedTask,default),"Rechaza más de ocho vectores");
   await Reject<ArgumentException>(()=>budget.QueueSaveAsync(new[]{new float[255]},(_,_)=>Task.CompletedTask,default),"Rechaza dimensión distinta de 256");
   await Reject<ArgumentException>(()=>budget.QueueSaveAsync(new[]{Enumerable.Repeat(float.NaN,256).ToArray()},(_,_)=>Task.CompletedTask,default),"Rechaza valores no finitos");
  }
  var finish=Barrier();var started=Barrier();var disposeDrain=new SemanticBatchPipeline();await disposeDrain.QueueSaveAsync(async _=>{started.SetResult();await finish.Task;},default);await started.Task;
  var disposing=disposeDrain.DisposeAsync().AsTask();Check(!disposing.IsCompleted,"Dispose espera al checkpoint pendiente");finish.SetResult();await disposing;

  var race=new SemanticBatchPipeline();var raceStarted=Barrier();var releaseRace=Barrier();bool racedWrite=false;
  await race.QueueSaveAsync(async _=>{raceStarted.SetResult();await releaseRace.Task;},default);await raceStarted.Task;
  var racedQueue=race.QueueSaveAsync(_=>{racedWrite=true;return Task.CompletedTask;},default);var racedDispose=race.DisposeAsync().AsTask();releaseRace.SetResult();
  await Reject<ObjectDisposedException>(()=>racedQueue,"Dispose durante encolado impide arrancar el siguiente writer");await racedDispose;
  Check(!racedWrite,"El cierre concurrente no deja un segundo guardado huérfano");

  Exception? both=null;var encodeFailure=new InvalidOperationException("encode failed");var saveFailure=new IOException("save failed");
  try{await SemanticBatchPipeline.RunAsync(async p=>{await p.QueueSaveAsync(_=>Task.FromException(saveFailure),default);throw encodeFailure;});}catch(Exception error){both=error;}
  Check(both is AggregateException aggregate&&aggregate.InnerExceptions.Contains(encodeFailure)&&aggregate.InnerExceptions.Contains(saveFailure),"RunAsync conserva ambos errores si inferencia y checkpoint fallan");
  bool drained=false;await Reject<InvalidOperationException>(()=>SemanticBatchPipeline.RunAsync(async p=>{await p.QueueSaveAsync(_=>{drained=true;return Task.CompletedTask;},default);throw encodeFailure;}),"RunAsync conserva el error de inferencia");
  Check(drained,"Un error de inferencia no abandona el guardado exitoso");
  Console.WriteLine($"{checks} comprobaciones de pipeline aprobadas; sin SQLite, modelos, UI o GPU.");
 }
}
