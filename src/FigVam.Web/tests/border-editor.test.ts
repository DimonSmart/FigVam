import { describe, expect, it } from 'vitest';
import { borderAppearance, borderDisplayValue, borderRadius } from '../src/ui/border-editor';
describe('border appearance',()=>{
  it('uses the general radius only for absent corners, not explicit zero',()=>{
    const values={cornerRadius:{type:'number' as const,value:8},
      radiusTopRight:{type:'geometry' as const,radius:24},
      radiusBottomRight:{type:'number' as const,value:0}};
    expect(borderRadius(values,'radiusTopLeft')).toBe(8);
    expect(borderDisplayValue('radiusTopRight',values)).toBe('24');
    expect(borderAppearance(values)).toMatchObject({borderTopLeftRadius:8,borderTopRightRadius:24,borderBottomLeftRadius:8,borderBottomRightRadius:0});
  });
  it('keeps a zero border width, alpha and line pattern',()=>{
    expect(borderAppearance({borderWidth:{type:'number',value:0},borderColor:{type:'color',red:10,green:20,blue:30,alpha:128},
      borderPattern:{type:'enum',value:'Dotted'}})).toMatchObject({borderWidth:0,borderColor:'#0A141E80',borderStyle:'dotted'});
  });
  it('inherits missing side values but preserves zero and an independent color',()=>{
    const values={borderWidth:{type:'number' as const,value:1},borderBottomWidth:{type:'number' as const,value:3},
      borderLeftWidth:{type:'number' as const,value:0},borderBottomColor:{type:'color' as const,red:97,green:97,blue:97,alpha:255}};
    expect(borderAppearance(values)).toMatchObject({borderWidth:1,borderBottomWidth:3,borderLeftWidth:0,borderBottomColor:'#616161FF'});
    expect(borderDisplayValue('borderRightWidth',values)).toBe('1');
    expect(borderDisplayValue('borderLeftWidth',values)).toBe('0');
    expect(borderAppearance(values).borderRightWidth).toBeUndefined();
  });
});
