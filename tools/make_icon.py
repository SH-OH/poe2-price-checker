from PIL import Image, ImageDraw, ImageFilter
import math, sys
S=1024
def radial(size, inner, outer, center, radius):
    img=Image.new("RGBA",(size,size),(0,0,0,0))
    px=img.load()
    cx,cy=center
    for y in range(size):
        for x in range(size):
            d=math.hypot(x-cx,y-cy)/radius
            t=min(1,d)
            px[x,y]=tuple(int(inner[i]+(outer[i]-inner[i])*t) for i in range(3))+(255,)
    return img

def build(detail=True):
    img=Image.new("RGBA",(S,S),(0,0,0,0))
    # background rounded square with vertical gradient
    bg=Image.new("RGBA",(S,S))
    d=ImageDraw.Draw(bg)
    for y in range(S):
        t=y/S
        c=(int(0x2a+(0x0c-0x2a)*t),int(0x25+(0x0a-0x25)*t),int(0x23+(0x09-0x23)*t),255)
        d.line([(0,y),(S,y)],fill=c)
    mask=Image.new("L",(S,S),0)
    ImageDraw.Draw(mask).rounded_rectangle([24,24,S-24,S-24],radius=210,fill=255)
    img.paste(bg,(0,0),mask)
    d=ImageDraw.Draw(img)
    d.rounded_rectangle([24,24,S-24,S-24],radius=210,outline=(0x6d,0x28,0xd9,255),width=22 if detail else 34)
    # magnifier geometry
    cx,cy,r=(430,430,250) if detail else (440,440,300)
    # handle
    ang=math.radians(45)
    hx0,hy0=cx+(r+20)*math.cos(ang),cy+(r+20)*math.sin(ang)
    hx1,hy1=cx+(r+(260 if detail else 190))*math.cos(ang),cy+(r+(260 if detail else 190))*math.sin(ang)
    hw=110 if detail else 140
    d.line([(hx0,hy0),(hx1,hy1)],fill=(0x5b,0x21,0xb6,255),width=hw)
    d.ellipse([hx1-hw/2,hy1-hw/2,hx1+hw/2,hy1+hw/2],fill=(0x5b,0x21,0xb6,255))
    d.line([(hx0,hy0),(hx1-10,hy1-10)],fill=(0x8b,0x5c,0xf6,255),width=int(hw*0.35))
    # orb inside lens (gold radial)
    orb_r=r-60
    orb=radial(S,(0xff,0xe9,0xa8),(0xa8,0x6a,0x1f),(cx-orb_r*0.35,cy-orb_r*0.4),orb_r*1.55)
    om=Image.new("L",(S,S),0)
    ImageDraw.Draw(om).ellipse([cx-orb_r,cy-orb_r,cx+orb_r,cy+orb_r],fill=255)
    img.paste(orb,(0,0),om)
    if detail:
        # inner glyph: a small diamond facet + rim
        d.ellipse([cx-orb_r,cy-orb_r,cx+orb_r,cy+orb_r],outline=(0x7a,0x4a,0x12,255),width=10)
        k=orb_r*0.42
        d.polygon([(cx,cy-k),(cx+k*0.72,cy),(cx,cy+k),(cx-k*0.72,cy)],fill=(0xff,0xf6,0xd8,235))
        d.polygon([(cx,cy-k),(cx+k*0.72,cy),(cx,cy)],fill=(0xf0,0xc8,0x70,255))
        # highlight
        hl=Image.new("RGBA",(S,S),(0,0,0,0))
        ImageDraw.Draw(hl).ellipse([cx-orb_r*0.72,cy-orb_r*0.82,cx-orb_r*0.12,cy-orb_r*0.38],fill=(255,255,255,110))
        hl=hl.filter(ImageFilter.GaussianBlur(14))
        img.alpha_composite(hl)
    # lens ring
    ring_w=62 if detail else 90
    d.ellipse([cx-r,cy-r,cx+r,cy+r],outline=(0x8b,0x5c,0xf6,255),width=ring_w)
    d.ellipse([cx-r+ring_w*0.25,cy-r+ring_w*0.25,cx+r-ring_w*0.25,cy+r-ring_w*0.25],outline=(0xc4,0xb5,0xfd,255),width=10)
    return img

big=build(True)
small=build(False)
out=sys.argv[1]
big.save(out+"/icon-1024.png")
sizes=[256,128,64,48,40,32,24,20,16]
frames=[]
for s in sizes:
    src=big if s>=40 else small
    frames.append(src.resize((s,s),Image.LANCZOS))
frames[0].save(out+"/app.ico",format="ICO",sizes=[(s,s) for s in sizes],append_images=frames[1:])
# preview sheet
sheet=Image.new("RGBA",(256+128+64+48+32+24+16+8*10,256+20),(40,40,40,255))
x=8
for f in frames:
    if f.size[0] in (40,20): continue
    sheet.alpha_composite(f,(x,8)); x+=f.size[0]+8
sheet.save(out+"/preview.png")
