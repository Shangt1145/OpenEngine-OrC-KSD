import numpy as np, wave
r=48000
a=np.zeros(4*r)
rng=np.random.default_rng(112)
def strike(pos,amp,tail,hz,noise=0):
    j=round(pos*r);t=np.arange(len(a)-j)/r
    s=sum(w*np.sin(6.283*f*t)*np.exp(-t/tail/d) for w,f,d in [(1,hz,1),(.39,hz*2.81,.54),(.18,hz*5.73,.4)])
    a[j:]+=amp*(s*(1-np.exp(-t*2400))+noise*rng.normal(size=len(t))*np.exp(-t/.009))
def air(start,duration,vol,n):
    j=int(start*r);end=j+int(duration*r)
    z=np.convolve(rng.normal(size=end-j),np.ones(n)/np.sqrt(n),'same')
    a[j:end]+=z*vol*np.sin(np.linspace(0,np.pi,len(z)))**2
air(.03,1,.036,67);air(.51,.58,.041,14)
strike(.995,.18,.065,185,.38)
strike(1.09,.34,.13,103,.32);strike(1.096,.1,.084,1533,.16)
air(1.11,.91,.038,120)
for k in range(9): strike(1.22+.078*k,.017,.008,740,.28)
strike(2,.34,.17,67,.26);strike(2.02,.12,.052,560,.15)
strike(2.216,.08,.045,800,.26);air(2.18,.72,.046,18)
strike(2.844,.32,.24,62,.09);strike(2.85,.06,.19,1740,.17)
a[-10000:]*=np.linspace(1,0,10000)
with wave.open('OE-Pipe/Mechanism.wav','wb') as out:
    out.setparams((2,2,r,0,'NONE','NONE'))
    out.writeframes((np.column_stack([a+.12*np.roll(a,1711),a+.11*np.roll(a,2081)])*28000).astype('<i2').tobytes())
