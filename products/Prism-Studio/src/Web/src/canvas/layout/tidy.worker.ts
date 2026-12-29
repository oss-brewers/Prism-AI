// The worker of "Tidy": lays the graph out off the page's thread.
import { layoutGraph, type TidyInput } from './tidy';

self.onmessage = (event: MessageEvent<TidyInput>) => {
  void layoutGraph(event.data).then((result) => self.postMessage(result));
};
