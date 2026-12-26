import {it,expect} from "vitest";
import {canFields,parseCanFields} from "./canFields.js";

it("round trips identifiers and leading zero bytes between manual and test editing",()=>{
 const frame={channel:"CAN1",extended:true,canId:0x18FF5027,data:[0,5,171,255]};
 const fields=canFields(frame);
 expect(fields).toMatchObject({canId:"18FF5027",data:"00 05 AB FF"});
 expect(parseCanFields(fields)).toEqual(frame);
 expect(parseCanFields({...fields,extended:false})).toBeUndefined();
 expect(parseCanFields({...fields,canId:"20000000"})).toBeUndefined();
 expect(parseCanFields({...fields,extended:false,canId:"7FF",data:"0x0a, 04"})?.data).toEqual([10,4]);
 for(const data of ["", "101", "XX", "1 2 3 4 5 6 7 8 9"])expect(parseCanFields({...fields,data})).toBeUndefined();
});
