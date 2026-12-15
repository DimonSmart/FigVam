import { createContext,useContext } from 'react';
import { Button } from '../../ui/Button';

export const DatasetNavigationContext=createContext<((id:string)=>void)|undefined>(undefined);
export function OpenDatasetButton({id}:{id:string|null|undefined}){
  const open=useContext(DatasetNavigationContext);
  return open&&id?<Button type="button" onClick={()=>open(id)}>Open dataset</Button>:null;
}
